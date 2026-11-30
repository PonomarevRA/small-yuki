const test=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const {JSDOM}=require('jsdom');

/** Exercises the actual pinned loader and host adapter without manufacturing model progress. */
test('startup loader pauses decoration, stops on ready/error and releases on pagehide',async()=>{
  const {mountModelStartup}=await import('../src/SmallYuki.Control/wwwroot/assets/model-startup.js');
  const html=fs.readFileSync(path.join(__dirname,'../src/SmallYuki.Control/wwwroot/index.html'),'utf8');
  const dom=new JSDOM(html,{pretendToBeVisual:true});
  try{
    const doc=dom.window.document;
    const control=mountModelStartup(doc,dom.window);
    const host=doc.getElementById('model-startup-loader');
    assert.equal(host.hidden,true);
    control.update({phase:'StartingServer',canChat:false});
    assert.equal(host.hidden,false);
    assert.match(host.textContent,/подождите/);
    assert.equal(host.querySelector('[aria-valuenow]'),null);
    doc.getElementById('model-startup-motion').click();
    assert.equal(host.querySelector('.ag-loading-indicator').dataset.motion,'paused');
    control.update({phase:'Ready',canChat:true});assert.equal(host.hidden,true);
    control.update({phase:'StartingServer',canChat:false});assert.equal(host.hidden,false);
    control.update({phase:'Failed',canChat:false});assert.equal(host.hidden,true);
    control.update(undefined);assert.equal(host.hidden,true);
    dom.window.dispatchEvent(new dom.window.Event('pagehide'));
    control.update({phase:'StartingServer',canChat:false});
    assert.equal(host.querySelector('.ag-loading-indicator'),null);
    assert.equal(host.hidden,true);
  }finally{dom.window.close();}
});
