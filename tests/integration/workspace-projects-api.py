"""Run isolated Control API/project ownership checks, with an optional headless browser.

Requires a built Control DLL. Only generated temporary roots are touched; the installed app is never used.
"""
import argparse, http.server, threading, json, subprocess, os, time, pathlib, urllib.request, urllib.error, urllib.parse, shutil, re, tempfile, statistics
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--source',type=pathlib.Path,default=pathlib.Path(__file__).resolve().parents[2])
parser.add_argument('--artifacts',type=pathlib.Path)
parser.add_argument('--skip-browser',action='store_true')
args=parser.parse_args()
base=(args.artifacts or pathlib.Path(tempfile.mkdtemp(prefix='yuki-project-api-'))).resolve();base.mkdir(parents=True,exist_ok=True)
source=args.source.resolve();run=pathlib.Path(tempfile.mkdtemp(prefix='runtime-',dir=base));artifacts=base
for name in ['alpha','bravo','global','data','models']:(run/name).mkdir(parents=True,exist_ok=True)
for folder,marker in [('alpha','ALPHA_SOURCE'),('bravo','BRAVO_SOURCE'),('global','GLOBAL_SOURCE')]: (run/folder/'README.md').write_text(marker)
(run/'alpha/AGENTS.md').write_text('ALPHA_AGENTS: отвечай по-русски.')
(run/'models/fixture.gguf').write_text('Owned HTTP fixture only; never started as a real model.')
class Model(http.server.BaseHTTPRequestHandler):
 """Capture selected model evidence and return controlled text without external inference."""
 prompts=[];output='Ответ по зарегистрированной папке.';hold=None;started=threading.Event()
 def log_message(self,*args):pass
 def do_GET(self):
  """Expose the fixture model identity for Control health checks."""
  data=json.dumps({'data':[{'id':'fixture'}]}).encode();self.send_response(200);self.send_header('Content-Type','application/json');self.end_headers();self.wfile.write(data)
 def do_POST(self):
  """Read fixed/chunked prompts and optionally hold one response for the deletion race."""
  body=b''
  if self.headers.get('Transfer-Encoding','').lower()=='chunked':
   while True:
    count=int(self.rfile.readline().strip().split(b';')[0],16)
    if count==0:self.rfile.readline();break
    body+=self.rfile.read(count);self.rfile.read(2)
  else:body=self.rfile.read(int(self.headers.get('Content-Length','0')))
  data=json.loads(body);Model.prompts.append('\n'.join(m['content'] for m in data.get('messages',data.get('Messages',[]))))
  Model.started.set()
  if Model.hold is not None:Model.hold.wait(timeout=8)
  body=json.dumps({'choices':[{'message':{'role':'assistant','content':Model.output},'finish_reason':'stop'}]}).encode();self.send_response(200);self.send_header('Content-Type','application/json');self.end_headers();self.wfile.write(body)
server=http.server.ThreadingHTTPServer(('127.0.0.1',0),Model);threading.Thread(target=server.serve_forever,daemon=True).start()
env={k:v for k,v in os.environ.items() if not k.startswith(('SMALL_YUKI_','ASPNETCORE_'))};env.update({'SMALL_YUKI_HOME':str(run),'SMALL_YUKI_DATA_PATH':str(run/'data'),'SMALL_YUKI_WORKSPACE_ROOT':str(run/'global'),'SMALL_YUKI_LLAMA_BASE_URL':f'http://127.0.0.1:{server.server_port}/v1/','SMALL_YUKI_CONTROL_PORT':'0','SMALL_YUKI_MODEL_PATH':str(run/'models/fixture.gguf'),'SMALL_YUKI_MODEL_PATH_EXPLICIT':'1','SMALL_YUKI_AUTO_DOWNLOAD_MODEL':'0','SMALL_YUKI_LLAMA_SERVER_BIN':str(run/'no-managed-model-server'),'SMALL_YUKI_REQUEST_TIMEOUT_SECONDS':'10'})
binary=source/'src/SmallYuki.Control/bin/Debug/net10.0/SmallYuki.Control.dll';shutil.copytree(source/'src/SmallYuki.Control/wwwroot',binary.parent/'wwwroot',dirs_exist_ok=True)
process=None;url=None;log=None

def start():
 """Start our isolated Control process and discover its assigned loopback port."""
 global process,url,log
 log=open(base/'runtime-control.log','w');process=subprocess.Popen(['dotnet',str(binary)],cwd=source,env=env,stdout=log,stderr=subprocess.STDOUT)
 for _ in range(100):
  if process.poll() is not None:raise RuntimeError('Control exited: '+(base/'runtime-control.log').read_text()[-5000:])
  text=(base/'runtime-control.log').read_text();match=re.search(r'Now listening on: (http://127\.0\.0\.1:\d+)',text)
  if match:url=match.group(1);return
  time.sleep(.1)
 raise TimeoutError('Control did not bind')

def stop():
 """Join only the fixture-owned Control process and close its log."""
 global process,log
 if process is not None:
  process.terminate()
  try:process.wait(timeout=8)
  except subprocess.TimeoutExpired:process.kill();process.wait()
  process=None
 if log is not None:log.close();log=None

def call(path,body=None,method=None,origin=None,headers=None):
 """Return status and JSON for one bounded request, including expected HTTP errors."""
 data=None if body is None else json.dumps(body).encode();request=urllib.request.Request(url+path,data=data,method=method,headers={'Content-Type':'application/json','Origin':origin or url,**(headers or {})})
 try:
  with urllib.request.urlopen(request,timeout=20) as response:
   raw=response.read();return response.status,json.loads(raw) if raw else None
 except urllib.error.HTTPError as error:return error.code,json.loads(error.read() or b'{}')

try:
 start();assert call('/api/health')[0]==200
 # The same host boundary protects general reads/configuration as well as project writes.
 assert call('/api/policy',origin='http://unrelated.invalid')[0]==403
 assert call('/api/policy',{},method='PUT',origin='http://unrelated.invalid')[0]==403
 rebound='attacker.invalid:'+str(urllib.parse.urlparse(url).port)
 assert call('/api/policy',headers={'Host':rebound},origin='http://'+rebound)[0]==403

 assert call('/api/workspace-projects',{'name':'Bad','rootPath':str(run/'alpha')},origin='http://unrelated.invalid')[0]==403
 a=call('/api/workspace-projects',{'name':'Alpha','rootPath':str(run/'alpha'),'instructions':'ALPHA_PREFERENCE'})[1]
 b=call('/api/workspace-projects',{'name':'Bravo','rootPath':str(run/'bravo')})[1]
 assert call('/api/workspace-projects',{'name':'Duplicate','rootPath':str(run/'alpha')})[1]['id']==a['id']
 assert call('/api/workspace-projects',{'name':'Missing','rootPath':str(run/'missing')})[0]==400
 assert not (run/'missing').exists()
 a1=call('/api/chats',{'title':'Alpha first','projectId':a['id']})[1];a2=call('/api/chats',{'title':'Alpha second','projectId':a['id']})[1]
 b1=call('/api/chats',{'title':'Bravo first','projectId':b['id']})[1];n=call('/api/chats',{'title':'General'})[1]
 # Context-preview benchmark: directory enumeration is deliberately irrelevant to a typing estimate.
 for index in range(750):(run/'alpha'/f'ignored-{index}.dat').write_text('synthetic source enumeration workload')
 preview_samples=[];preview_calls=len(Model.prompts)
 for index in range(22):
  started=time.perf_counter();status,receipt=call('/api/chats/'+a1['id']+'/context?message=Draft');elapsed=(time.perf_counter()-started)*1000
  assert status==200,(status,receipt)
  if index>=2:preview_samples.append(elapsed)
 assert len(Model.prompts)==preview_calls
 preview_samples.sort();(base/'context-preview-performance.json').write_text(json.dumps({'format':'yuki-context-preview-bench/v1','sourceEntries':752,'iterations':20,'warmup':2,'p50Milliseconds':preview_samples[9],'p95Milliseconds':preview_samples[18],'samplesMilliseconds':preview_samples,'modelCalls':0},indent=2))
 # End context-preview benchmark.
 assert [c['id'] for c in call('/api/chats')[1]]==[n['id']]
 assert {c['id'] for c in call('/api/chats?projectId='+a['id'])[1]}=={a1['id'],a2['id']}
 before=len(Model.prompts);assert call('/api/chat',{'message':'Привет','chatId':a1['id'],'projectId':b['id']})[0]==409;assert len(Model.prompts)==before
 status,answer=call('/api/chat',{'message':'Привет, что написано в README?','chatId':a1['id'],'projectId':a['id']});assert status==200,(status,answer)
 assert answer['workspaceProject']['projectId']==a['id']
 prompt=Model.prompts[-1];assert 'ALPHA_SOURCE' in prompt and 'ALPHA_PREFERENCE' in prompt and 'ALPHA_AGENTS' in prompt
 assert 'BRAVO_SOURCE' not in prompt and 'GLOBAL_SOURCE' not in prompt
 updated=call('/api/workspace-projects/'+a['id'],{'name':'Alpha','instructions':'LATEST_RULE','expectedUpdatedAt':a['updatedAt']},method='PUT');assert updated[0]==200
 assert call('/api/workspace-projects/'+a['id'],{'name':'Old','instructions':'STALE_RULE','expectedUpdatedAt':a['updatedAt']},method='PUT')[0]==409
 (base/'runtime-fixture.json').write_text(json.dumps({'url':url,'alpha':a['id'],'bravo':b['id']}))
 if not args.skip_browser:subprocess.run(['node',str(pathlib.Path(__file__).with_name('workspace-projects-browser.cjs')),str(base)],env=os.environ.copy(),check=True,timeout=90)
 deleted=call('/api/chats',{'title':'Delete race','projectId':a['id']})[1]
 Model.started=threading.Event();Model.hold=threading.Event();outcomes={}
 def send_blocked():outcomes['send']=call('/api/chat',{'message':'Привет','chatId':deleted['id'],'projectId':a['id']})
 def delete_blocked():outcomes['delete']=call('/api/chats/'+deleted['id'],method='DELETE')
 sender=threading.Thread(target=send_blocked);sender.start();assert Model.started.wait(timeout=3)
 deleter=threading.Thread(target=delete_blocked);deleter.start();time.sleep(.15);assert deleter.is_alive()
 Model.hold.set();sender.join(timeout=5);deleter.join(timeout=5);Model.hold=None
 assert outcomes['send'][0]==200 and outcomes['delete'][0]==204
 assert call('/api/chats/'+deleted['id'])[0]==404
 assert not any(entry.get('chatId')==deleted['id'] for entry in call('/api/history')[1])
 Model.output='я'*60000+' END';status,long=call('/api/chat',{'message':'Привет','chatId':a2['id'],'projectId':a['id']});assert status==200 and long['message']==Model.output
 assert call('/api/chats/'+a2['id'])[1]['entries'][0]['output']==Model.output
 current=next(item for item in call('/api/workspace-projects')[1] if item['id']==a['id']);current['archived']=True
 assert call('/api/workspace-projects/'+a['id'],current,method='PUT')[0]==200
 before=len(Model.prompts);assert call('/api/chat',{'message':'Привет','chatId':a1['id'],'projectId':a['id']})[0]==400;assert len(Model.prompts)==before
 current['archived']=False;assert call('/api/workspace-projects/'+a['id'],current,method='PUT')[0]==200
 stop();start()
 restored=call('/api/workspace-projects')[1];expected_rule='LATEST_RULE' if args.skip_browser else 'UPDATED_PROJECT_RULE';assert any(p['id']==a['id'] and p['instructions']==expected_rule for p in restored)
 assert call('/api/chats/'+a2['id'])[1]['entries'][0]['output']==Model.output
 (artifacts/'runtime-api-check.json').write_text(json.dumps({'passed':True,'actualControlApi':True,'model':'captured HTTP fixture, no real-model claim','crossOriginDenied':True,'globalReadAndWriteOriginDenied':True,'dnsRebindingHostDenied':True,'projectMismatchDeniedBeforeModel':True,'rootSourceIsolation':True,'chatOwnershipAndFiltering':True,'archivePreservesFilesAndBlocksModel':True,'stalePreferencesDenied':True,'deleteWaitsForTurnAndDoesNotResurrectHistory':True,'restartPreservesPreferencesAndChats':True,'longAnswerCharacters':len(Model.output),'modelCalls':len(Model.prompts)},indent=2))
 print('PASS: real Control endpoints, root/Origin/chat ownership, 60004-char persistence and restart. Artifacts: '+str(base),flush=True)
finally:stop();server.shutdown();server.server_close();shutil.rmtree(run)
