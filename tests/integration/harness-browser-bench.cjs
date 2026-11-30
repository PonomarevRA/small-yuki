/**
 * Measure actual Chromium catalog refresh at 100 synthetic projects. The owned static server exposes only wwwroot
 * and fixed JSON fixtures. Times include DOM/layout frames, exclude inference and do not claim field INP or native RSS.
 */
const http = require('node:http'), fs = require('node:fs'), path = require('node:path');
const { chromium } = require('playwright');
const source = path.resolve(process.argv[2] || path.join(__dirname, '../..'));
const output = process.argv[3];
const root = path.join(source, 'src/SmallYuki.Control/wwwroot');
const projects = Array.from({length:100}, (_,i) => ({id:i.toString(16).padStart(32,'0'),name:`Project ${i}`,rootPath:`/synthetic/project-${i}`,instructions:'',archived:false,updatedAt:'2026-10-30T00:00:00Z'}));
const contentTypes = {'.css':'text/css','.js':'text/javascript','.html':'text/html','.svg':'image/svg+xml','.png':'image/png'};
const server = http.createServer((req,res) => {
  const url = new URL(req.url,'http://127.0.0.1');
  if(url.pathname.startsWith('/api/')) {
    res.setHeader('Content-Type','application/json');
    const value = url.pathname === '/api/workspace-projects' ? projects : url.pathname === '/api/health' ? {llamaServerReachable:true,modelQueue:{active:0,waiting:0,limit:1}} : url.pathname === '/api/runtime-status' ? {llamaServerReachable:true,modelQueue:{active:0,waiting:0,limit:1},modelSetup:{canChat:true}} : [];
    res.end(JSON.stringify(value));return;
  }
  const file = path.resolve(root, '.'+(url.pathname==='/'?'/index.html':decodeURIComponent(url.pathname)));
  if(!file.startsWith(root+path.sep)){res.writeHead(404);res.end();return;}
  fs.readFile(file,(error,bytes)=>{if(error){res.writeHead(404);res.end();return;}res.setHeader('Content-Type',contentTypes[path.extname(file)]||'application/octet-stream');res.end(bytes);});
});

(async()=>{
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const browser = await chromium.launch({headless:true,...(process.env.SMALL_YUKI_BROWSER_EXECUTABLE?{executablePath:process.env.SMALL_YUKI_BROWSER_EXECUTABLE}:{})});
  try {
    const page = await browser.newPage({viewport:{width:1280,height:900}});
    const errors=[];page.on('pageerror',error=>errors.push(error.message));
    await page.goto(`http://127.0.0.1:${server.address().port}/?view=projects`);
    await page.waitForFunction(()=>document.querySelectorAll('#workspace-project-list .project-card').length===100);
    const samples=[];
    for(let i=0;i<14;i++) {
      const sample=await page.evaluate(()=>new Promise((resolve,reject)=>{
        const list=document.getElementById('workspace-project-list');
        const button=list.querySelector('button');button.focus();
        const start=performance.now();let mutations=0,settling=false;
        const timeout=setTimeout(()=>{observer.disconnect();reject(new Error('Refresh did not settle'));},5000);
        const observer=new MutationObserver(records=>{
          mutations+=records.filter(record=>record.type==='childList').length;
          if(settling||list.getAttribute('aria-busy')==='true')return;
          settling=true;
          requestAnimationFrame(()=>requestAnimationFrame(()=>{clearTimeout(timeout);observer.disconnect();resolve({milliseconds:performance.now()-start,childListMutations:mutations,focusRetained:document.activeElement===button,nodes:list.querySelectorAll('*').length});}));
        });
        observer.observe(list,{attributes:true,childList:true,subtree:true});
        document.getElementById('workspace-project-refresh').click();
      }));
      if(i>=2)samples.push(sample);
    }
    if(errors.length)throw new Error(errors.join('\n'));
    const times=samples.map(x=>x.milliseconds).sort((a,b)=>a-b);
    const result={format:'yuki-browser-bench/v1',browser:browser.version(),viewport:[1280,900],projects:100,iterations:12,warmup:2,
      p50Milliseconds:times[5],p95Milliseconds:times[11],childListMutationsPerRefresh:samples.map(x=>x.childListMutations),focusRetained:samples.every(x=>x.focusRetained),samples};
    const json=JSON.stringify(result,null,2);if(output)fs.writeFileSync(output,json);console.log(json);
  } finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;}).finally(()=>server.close());
