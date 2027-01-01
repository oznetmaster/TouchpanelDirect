// Offline DOM smoke test in an isolated, headless Edge profile. No processor traffic.
const fs=require('fs'),path=require('path'),cp=require('child_process'),url=require('url');
const run=path.resolve('Tests/obj/Browser-'+Date.now());
fs.mkdirSync(run,{recursive:true});
const html=fs.readFileSync('Installer/Setup.html','utf8');
const dest=path.join(run,'smoke.html');
fs.writeFileSync(dest,html.replace('</body>',"<script>addEventListener('error',e=>fetch('/result',{method:'POST',body:'ERROR '+e.message}));("+test.toString()+")()</script></body>"));
const edge=process.env.EDGE_EXE||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
const http=require('http');
const server=http.createServer((req,res)=>{
 if(req.url==='/result'&&req.method==='POST'){
  let result='';req.on('data',b=>result+=String(b).slice(0,260));req.on('end',()=>{
   console.log(result);process.exitCode=result.startsWith('PASS')?0:1;
   res.end('ok');clearTimeout(deadline);server.close()
  });return
 }
 if(req.url==='/'){res.setHeader('Content-Type','text/html; charset=utf-8');res.end(fs.readFileSync(dest));return}
 res.writeHead(404);res.end()
});
const deadline=setTimeout(()=>{console.log('Browser test timed out');server.close();process.exitCode=1},24000);
server.listen(0,'127.0.0.1',()=>{
 const child=cp.spawn(edge,['--headless=new','--disable-background-networking','--disable-sync','--no-first-run','--disable-extensions','--user-data-dir='+path.join(run,'browser'),'--virtual-time-budget=3000','--dump-dom','http://127.0.0.1:'+server.address().port+'/'],{windowsHide:true,stdio:'ignore'});
 child.on('error',e=>console.log(e.message));
});
async function test(){
 const log=document.createElement('output');document.body.prepend(log);
 try{
 const fetchBefore=window.fetch,macBefore=registration.mac;
 try{
  registration.mac=true;
  let calls=0,waits=0;
  const offline=()=>new Response(JSON.stringify({code:'networkUnreachable'}),{status:503});
  const wait=async ms=>{if(ms!==4000)throw Error('Retry delay');waits++};
  window.fetch=async path=>{
   if(path!=='/read/3')throw Error('Only inventory reads can retry');
   return ++calls===1?offline():new Response('{"rooms":[]}');
  };
  const result=await readSelection({index:3},wait);
  if(!result.rooms||calls!==2||waits!==1)throw Error('Local Network recovery');
  calls=waits=0;
  window.fetch=async()=>{calls++;return offline()};
  let reason='';
  try{await readSelection({index:3},wait)}catch(e){reason=e.message}
  if(!reason.includes('Local Network')||calls!==2||waits!==1)throw Error('Local Network guidance');
  calls=waits=0;
  window.fetch=async()=>{calls++;return new Response('{}',{status:401})};
  try{await readSelection({index:3},wait)}catch{}
  if(calls!==1||waits!==0)throw Error('Retried an authentication error');
 }finally{window.fetch=fetchBefore;registration.mac=macBefore;msg()}
 const click=async id=>{const el=document.querySelector('[data-do="'+id+'"]:not(:disabled)');if(!el||el.disabled)throw Error('Missing '+id);el.click();await Promise.resolve();await Promise.resolve()};
 const set=(name,v)=>{const el=document.querySelector('[data-bind="'+name+'"]');if(!el)throw Error(name);el.value=v;el.dispatchEvent(new Event('input',{bubbles:true}))};
 const help=id=>{const b=document.querySelector('[data-guide="'+id+'"]');if(!b)throw Error('Missing help '+id);b.focus();b.click();const g=document.getElementById('fieldGuide');if(!g.open||g.querySelector('section:not([hidden])').id!==(id||'start'))throw Error('Topic '+id);document.getElementById('guideClose').click();if(document.activeElement!==b)throw Error('Help lost focus')};
 if(!document.title.startsWith('Setup · Touchpanel Direct'))throw Error('Setup tab title');
 help('');help('connect');help('house');
 if(document.getElementById('guideTopic').options.length!==15)throw Error('Handbook incomplete');
 if(!document.querySelector('#simpl').textContent.includes('SimplMapping.csv')||!document.querySelector('#move').textContent.includes('Review restore')||!document.querySelector('#connect').textContent.includes('SDK 29'))throw Error('Missing dealer guidance');
 await click('offline');await click('new310');
 help('network');help('sources');help('simpl');
 const input=document.querySelector('[data-bind="r.Address"]');
 input.focus();const tip=document.getElementById(input.getAttribute('aria-describedby'));
 if(!tip||tip.getAttribute('role')!=='tooltip'||!tip.getClientRects().length)throw Error('Missing focus hint');
 document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}));
 if(tip.getClientRects().length)throw Error('Cannot close tooltip');
 set('r.RoomLabel','Study');set('r.RoomId','17');set('r.SourceName','Player');set('r.Address','192.0.2.15');set('r.IpId','36');
 await click('step3');help('buttons');help('house');set('b.0.Input','D719');await click('step4');
 if(document.querySelector('[data-do="plan"]').disabled||!document.body.textContent.includes('Basic checks passed'))throw Error('Plan check');
 dirty=false;await click('step1');await click('design');await click('manual');set('design.name','Living room');set('design.id','19');await click('panel');set('panel.0.id','25');set('panel.0.address','192.0.2.10');await click('equipment');set('equipment.0.name','Player');set('equipment.0.label','TV');
 if(!document.body.textContent.includes('Inventory complete'))throw Error('Planner check');
 dirty=false;project=null;
 sites=[{name:'Example',host:'192.0.2.50',index:0}];
 const example={location:9,label:'Study',source:'Player',childId:90,devices:[],panels:[
  {ipId:'39',address:'192.0.2.10',kind:'Touchpanel',state:'Ready',profileJson:templates['752']}]};
 api=async()=>({rooms:[],drivers:[{id:80,model:'Touchpanel Direct',values:{},version:'6',platform:{
  revision:'r1',unmatched:[],rooms:[example,{...example,location:10,label:'Spare',childId:91,panels:[]}]}}]});
 render(0);await click('site0');
 if(document.getElementById('new-90-39'))throw Error('Read-only deployment');
 if(!document.body.textContent.includes('No panel assigned')||!document.body.textContent.includes('IP ID 39 · Ready'))throw Error('Platform room list');
 await click('open0');await click('step3');await click('step4');
 if(!document.querySelector('[data-do="plan"]').disabled)throw Error('Unchanged platform edit');
 await click('step2');set('p.Name','Edited panel');await click('step3');await click('step4');
 let exported;save=plan=>{exported=plan};
 await click('plan');await Promise.resolve();
 if(exported?.platformEdit?.childId!==90||exported.build37)throw Error('Targeted profile export');
 dirty=false;
 if(document.querySelector('[data-do="apply:80"]'))throw Error('Read-only site allows write');
 sites[0].enableCommissioning=true;
 home.drivers[0].compatible=false;
 home.drivers[0].commissioningVersion='1.1.000.0151';
 if(writable(home.drivers[0])||!platformRooms().includes('Read only.'))throw Error('Incompatible platform enabled');
 const pulls=api,writes=[];
 api=async(route,payload)=>{
  if(!payload){const h=await pulls();h.drivers[0].version='1.1.000.0151';h.drivers[0].compatible=true;return h}
  if(route!=='apply/0'||payload.parent!==80||payload.revision!=='r1')throw Error('Destination');
  writes.push(payload);return {verified:true,child:payload.child||92,location:payload.location||11,run:'test'}
 };
 window.confirm=()=>false;
 await command('site0');
 document.getElementById('name80').value='Media room';
 await command('addroom:80');
 if(writes.length)throw Error('Cancel failed');
 window.confirm=()=>true;
 await command('addroom:80');
 if(writes[0]?.action!=='room'||writes[0].name!=='Media room')throw Error('Room commissioning');
 await command('panel:80:10');
 set('r.SourceName','Player');set('r.Address','192.0.2.45');set('r.IpId','45');
 await command('step4');
 if(!document.querySelector('[data-do="apply:80"]'))throw Error('Assignment missing');
 await command('apply:80');
 if(writes[1]?.action!=='assign'||writes[1].child!==91||writes[1].ipId!=='45')throw Error('Panel assignment');
 // A gateway belongs to the platform. RF numbers are local to it.
 window.confirm=()=>true;
 await command('site0');
 const labPlatform=home.drivers[0].platform;
 labPlatform.rooms[0].panels.push({kind:'TSR-302',ipId:'35',address:'192.0.2.34',rfId:'05',profileJson:JSON.stringify(templates['302'])});
 await command('remote:80:10');
 const chooseRF=(selector,value)=>{
  const control=document.querySelector(selector);
  if(!control)throw Error('Missing '+selector);
  control.value=value;
  control.dispatchEvent(new Event('input',{bubbles:true}));
 };
 chooseRF('[data-gateway]','35');
 if(room.Address!=='192.0.2.34'||document.querySelector('[data-add-rf] option[value="05"]'))throw Error('Existing gateway inventory');
 chooseRF('[data-add-rf]','06');
 chooseRF('[data-gateway]','');
 if(room.RemoteIds)throw Error('Stale remote');
 set('r.IpId','37');set('r.Address','192.0.2.36');set('r.SourceName','Player');
 chooseRF('[data-add-rf]','05');
 chooseRF('[data-add-rf]','06');
 if(checkProfile().length)throw Error(checkProfile().join(', '));
 await command('step4');
 await command('apply:80');
 const applied=writes[writes.length-1];
 if(applied?.kind!=='TSR-302'||applied.ipId!=='37'||applied.rfIds.join()!=='05,06')throw Error('RF selection');
 await command('open0');
 const localChoice=document.querySelector('[data-bind="s.1.ControlOnly"]');
 if(!localChoice)throw Error('Controls-only option missing');
 localChoice.checked=true;
 localChoice.dispatchEvent(new Event('input',{bubbles:true}));
 if(!profile.Sources[1].ControlOnly)throw Error('Control flag not updated');
 localChoice.checked=false;
 localChoice.dispatchEvent(new Event('input',{bubbles:true}));
 set('p.Name','Updated layout');await command('step4');await command('apply:80');
 if(writes[3]?.action!=='update'||writes[3].child!==90||JSON.parse(writes[3].profile).Name!=='Updated layout')throw Error('Profile update');
 const earlier=api;
 api=async(route,payload)=>{
  if(!payload){const h=await earlier(route);h.rooms=[{id:9,name:'Study',devices:[{id:61,name:'Player',model:'Media'}]}];return h}
  if(payload.action!=='previewActions')return earlier(route,payload);
  if(payload.actions.targets[1]!==61)throw Error('Equipment matching');
  return {review:'ticket',rows:['Available','Available','Protected','Matched','Unsupported'].map((status,i)=>({
    status,target:61,event:'control'+i,operation:'menuButton:right'}))}
 };
 await command('site0');
 await command('inspect:80:9');
 const checks=document.querySelectorAll('[data-event]');
 if(checks.length!==2)throw Error('Existing action exposed for write');
 checks[1].checked=false;
 await command('bind:80:9');
 if(writes[4]?.action!=='bindActions'||writes[4].actions.add.join()!=='control0'||writes[4].actions.review!=='ticket')throw Error('Action selection');
 await command('site0');
 const savedApi=api;
 const expected={target:61,operation:'menuButton:right',arguments:{action:'Pulse'}};
 let sent=null;
 api=async(path,req)=>{
  if(!req)return savedApi(path);
  if(req.action==='checkBindings')return {review:'check1',rows:[
   {event:'controlRight',status:'Changed',expected,current:[{...expected,target:77}]},
   {event:'controlLeft',status:'Untracked',expected:null,current:[expected]},
   {event:'controlBack',status:'Matched',expected,current:[expected]}]};
  sent=req;
  return {verified:true,restored:1,child:90,location:9,run:'offline'}
 };
 await command('audit:80:9');
 const report=document.getElementById('report90');
 const choice=report.querySelector('[data-decision=controlRight]');
 if(!choice||choice.value||report.querySelector('[data-state=Matched]').hidden!==true)throw Error('Unsafe repair defaults');
 await command('bindingHelp');
 const dialog=document.querySelector('dialog.bindingHelp');
 if(!dialog?.open)throw Error('Missing help');
 dialog.close();
 const approvedCheck=document.querySelector('[data-decision=controlLeft]');
 if(!approvedCheck||approvedCheck.type!=='checkbox'||approvedCheck.checked)throw Error('Original checkbox default');
 approvedCheck.checked=true;
 approvedCheck.dispatchEvent(new Event('input',{bubbles:true}));
 if(!report.querySelector('[data-summary]').textContent.includes('1 selected'))throw Error('Original checkbox state');
 approvedCheck.checked=false;
 const filterControl=report.querySelector('[data-bindingfilter]');
 filterControl.value='Untracked';
 filterControl.dispatchEvent(new Event('input',{bubbles:true}));
 if(!report.querySelector('[data-state=Changed]').hidden||report.querySelector('[data-state=Untracked]').hidden)throw Error('Filter');
 filterControl.value='all';
 filterControl.dispatchEvent(new Event('input',{bubbles:true}));
 choice.value='1';
 choice.dispatchEvent(new Event('input',{bubbles:true}));
 if(!report.querySelector('[data-summary]').textContent.includes('1 selected'))throw Error('Repair counter');
 window.confirm=()=>false;
 await command('repair:80:9');
 if(sent)throw Error('Cancelled repair sent');
 window.confirm=()=>true;
 await command('repair:80:9');
 if(sent?.action!=='restoreBindings'||sent.actions.review!=='check1'||sent.actions.replace.controlRight!==1||
  sent.actions.add.join()!=='controlRight')throw Error('Repair choice lost');
 api=savedApi;
 await command('site0');
 const realFetch=window.fetch,realConfirm=window.confirm;
 const pickProject=(slot,name)=>{
  const files=new DataTransfer(),input=document.getElementById(slot+'-90-39');
  files.items.add(new File(['fixture'],name));input.files=files.files;input.dispatchEvent(new Event('change',{bubbles:true}))
 };
 const output=document.getElementById('result-90-39');
 const sshEntry=document.getElementById('login-90-39');
 sshEntry.value='test-panel';
 let checksMade=0,deployments=0,blank=false;
 try{
  window.fetch=async(url,opts)=>{
   if(opts.method!=='POST'||opts.headers['X-Setup']!==key)throw Error('Request guard');
   if(url==='/project/0'){
    const f=opts.body,t=JSON.parse(f.get('target'));
    if(f.get('panelEntry')!=='test-panel'||t.child!==90||t.parent!==80||t.location!==9||t.ipId!=='39'||t.revision!=='r1'||
      (blank?f.has('previous')||f.get('firstInstall')!=='true':f.get('previous').name!=='Old.vtz'||f.has('firstInstall'))||f.get('project').name!=='Study.vtz')throw Error('Review body');
    checksMade++;
    return {ok:true,json:async()=>({ticket:'abc',address:'192.0.2.10',project:'Study',firstInstall:blank,link:blank?'empty-41794':null,previous:blank?null:'Old',hash:'abc',files:19,firmware:'test',serial:'example',same:false})}
   }
   if(url!=='/project/0/abc')throw Error('Wrong ticket');
   deployments++;
   return {ok:true,json:async()=>({address:'192.0.2.10',hash:'abc',files:19,verified:true,firstInstall:blank,rollback:blank?null:'previous.vtz'})}
  };
  pickProject('new','Source.vtp');await command('checkvtz:80:9:39');
  if(checksMade||!output.textContent.includes('compiled'))throw Error('VTP accepted');
  pickProject('new','Study.vtz');pickProject('old','Old.vtz');await command('checkvtz:80:9:39');
  if(!output.textContent.includes('Deploy project'))throw Error('Review failed '+output.textContent);
  sshEntry.dispatchEvent(new Event('change',{bubbles:true}));
  if(output.textContent||projectReviews.size)throw Error('Stale credential review');
  await command('checkvtz:80:9:39');
  pickProject('new','Study.vtz');
  if(output.textContent||projectReviews.size)throw Error('Stale file review');
  await command('checkvtz:80:9:39');
  window.confirm=()=>false;await command('loadvtz:80:9:39');
  if(deployments||checksMade!==3)throw Error('Deployment cancellation');
  window.confirm=()=>true;await command('loadvtz:80:9:39');
  if(deployments!==1||projectReviews.size||!output.textContent.includes('Ready on IP ID 39')||
   !output.textContent.includes('previous.vtz'))throw Error('Load result '+output.textContent);
  const first=document.getElementById('first-90-39'),prior=document.getElementById('old-90-39');
  blank=true;first.click();
  if(!first.checked||!prior.disabled||output.textContent)throw Error('First install mode');
  await command('checkvtz:80:9:39');
  if(!output.textContent.includes('Set CIP port 49483')||!output.textContent.includes('restart the panel')||!output.textContent.includes('Commission and install'))throw Error('First installation review '+output.textContent);
  first.click();if(projectReviews.size||prior.disabled)throw Error('Review retained after switching mode');
  first.click();await command('checkvtz:80:9:39');
  window.confirm=()=>false;await command('loadvtz:80:9:39');
  if(deployments!==1)throw Error('Commission cancelled');
  window.confirm=message=>message.includes('requires a panel restart');await command('loadvtz:80:9:39');
  if(deployments!==2||first.checked||prior.disabled||!output.textContent.includes('First installation complete')||
    output.textContent.includes('previous.vtz'))throw Error('First install completion '+output.textContent);
 }finally{window.fetch=realFetch;window.confirm=realConfirm}
 const clean={rooms:[{id:20,name:'Office',devices:[{id:43,name:'Player'}]}],drivers:[]};
 clean.archives=[{archive:'abc',saved:'Today',parent:12,location:20,room:'Office',devices:[43],rooms:1,sequences:2}];
 const beforeApi=api;
 let created=false,reviewCount=0;
 api=async(route,payload)=>{
  if(route==='read/0')return created?{...clean,drivers:[{id:85,model:'Touchpanel Direct',values:{},version:'1.1.000.0151',compatible:true,platform:{revision:'fresh',unmatched:[],rooms:[{location:20,childId:86,label:'Office',devices:[43],panels:[]}]}}]}:clean;
  if(route!=='platform/0'||payload.location!==20||payload.devices[0]!==43)throw Error('First platform target');
  if(!payload.review){reviewCount++;return {room:'Office',review:'abcdef',version:'1.1.000.0151',events:1,import:true}}
  if(payload.review!=='abcdef')throw Error('Unreviewed platform');
  created=true;return {parent:85,child:86,location:20,verified:true,run:'example'}
 };
 sites[0].enableCommissioning=false;await command('site0');
 if(document.getElementById('initialRoom'))throw Error('Read only platform');
 sites[0].enableCommissioning=true;await command('site0');
 await command('migrateFill');
 if(!document.querySelector('#devicesFirst input').checked)throw Error('First room migration selection');
 window.confirm=()=>false;await command('firstPlatform');
 if(created||reviewCount!==1)throw Error('Platform cancel');
 window.confirm=t=>t.includes('Office')&&t.includes('1.1.000.0151');
 await command('firstPlatform');
 if(!created||document.getElementById('initialRoom')||!document.querySelector('[data-do="panel:85:20"]'))throw Error('First platform placement');
 const migrated=home;
 let restores=0;
 api=async(route,payload)=>{
  if(route==='read/0')return migrated;
  if(route!=='migration/0'||payload.parent!==85)throw Error('Migration target');
  if(payload.action==='restore'&&payload.review){if(payload.review!=='approved')throw Error('Missing approval');restores++}
  return {archive:'abc',review:'approved',children:1,panels:3,sequences:2,matched:2,missing:[],verified:true};
 };
 await command('migrateSave');
 if(!document.querySelector('[data-do="migrateRestore"]'))throw Error('Restore not offered');
 window.confirm=()=>false;await command('migrateRestore');
 if(restores)throw Error('Restore cancellation');
 window.confirm=t=>t.includes('2 sequences');await command('migrateRestore');
 if(restores!==1)throw Error('Restore not verified');
 if(document.body.innerText.includes('Move Utility')||document.querySelector('[data-do^=copyprofile]'))
  throw Error('Unsupported conversion controls');
 let calls=0;
 api=async(route,payload)=>{
  if(route!=='sites/add'||payload.name!=='Test room'||payload.host!=='lab.invalid')throw Error('Bad processor form');
  calls++;
  if(calls===1){
   if(payload.enableCommissioning||payload.weatherKeyFile||payload.noWeather)throw Error('Read-only default');
   throw Error('That address is already saved.');
  }
  if(!payload.enableCommissioning||!payload.noWeather||payload.weatherKeyFile)throw Error('Commissioning choice');
  return [{index:0,name:payload.name,host:payload.host,enableCommissioning:true}];
 };
 await command('addProcessor');
 const addForm=document.getElementById('addSite');
 if(!addForm)throw Error('Processor form missing');
 addForm.elements.namedItem('name').value='Test room';
 addForm.elements.host.value='lab.invalid';
 addForm.elements.bindings.value='~/Demo.json';
 addForm.requestSubmit();
 await new Promise(resolve=>setTimeout(resolve,5));
 if(calls!==1||document.getElementById('addError').hidden||addForm.elements.namedItem('name').value!=='Test room')throw Error('Duplicate handling');
 const change=(control,value)=>{control.value=value;control.dispatchEvent(new Event('change',{bubbles:true}))};
 change(addForm.elements.access,'live');
 if(addForm.checkValidity())throw Error('Missing weather decision');
 change(addForm.elements.weather,'key');
 if(addForm.checkValidity())throw Error('Empty weather key path');
 change(addForm.elements.weather,'none');
 addForm.requestSubmit();
 await new Promise(resolve=>setTimeout(resolve,5));
 if(calls!==2||document.getElementById('addSite')||!document.querySelector('[data-do=site0]'))throw Error('Registration without restart');
 await command('addProcessor');
 await command('cancelProcessor');
 if(document.getElementById('addSite')||calls!==2)throw Error('Cancel');

 // The Mac-only action inherits the white header foreground. Check it before hover.
 const picker=document.getElementById('site');
 picker.insertAdjacentHTML('afterend',btn('Quit installer','quitInstaller'));
 const quit=document.querySelector('header [data-do="quitInstaller"]');
 const luminance=rgb=>{
  const linear=rgb.match(/\d+/g).slice(0,3).map(v=>v/255).map(v=>v<=0.04045?v/12.92:((v+0.055)/1.055)**2.4);
  return linear[0]*0.2126+linear[1]*0.7152+linear[2]*0.0722;
 };
 for(const scheme of ['light','dark']){
  document.documentElement.style.colorScheme=scheme;
  for(const button of document.querySelectorAll('header button')){
   const style=getComputedStyle(button);
   const fg=luminance(style.color),bg=luminance(style.backgroundColor);
   if((Math.max(fg,bg)+0.05)/(Math.min(fg,bg)+0.05)<4.5)throw Error('Header contrast '+scheme+' '+button.textContent);
  }
 }
 document.documentElement.style.removeProperty('color-scheme');
 let attempts=0;
 const fakeTab={history:{length:2},close(){attempts++}};
 closeInstallerTab(fakeTab);
 if(attempts)throw Error('Existing tab with browsing history was closed');
 fakeTab.history.length=1;
 closeInstallerTab(fakeTab);
 if(attempts!==1)throw Error('Fresh installer tab was left open');
 const originalClose=window.close;
 const originalConfirm=window.confirm;
 const initialTitle=document.title;
 let closeCalls=0,quitCalls=0;
 window.close=()=>{closeCalls++};
 const acceptQuit=async route=>{if(route!=='quit')throw Error('Unexpected call');quitCalls++;return {closed:true}};
 api=acceptQuit;
 window.confirm=()=>false;
 await command('quitInstaller');
 if(quitCalls||closeCalls||document.title!==initialTitle)throw Error('Cancelled quit changed tab');
 window.confirm=()=>true;
 api=async()=>({closed:false});
 let failed=false;
 try{await command('quitInstaller')}catch{failed=true}
 if(!failed||closeCalls||document.title!==initialTitle)throw Error('Unconfirmed quit changed tab');
 api=acceptQuit;
 await command('quitInstaller');
 if(quitCalls!==1||closeCalls!==(history.length===1?1:0)||document.title!=='Closed · Touchpanel Direct'||
    !document.body.textContent.includes('⌘W'))throw Error('Quit tab fallback');
 window.close=originalClose;
 window.confirm=originalConfirm;
 api=beforeApi;
 log.textContent='PASS Local Network recovery and retry limits, setup and closed tab titles, quit confirmation and browser fallback, header contrast, platform backup, first room, review and restore, gateway selector and multiple RF IDs, first platform and child, blank-panel commissioning, VTZ review, cancellation and deployment, browser wizard, planner, export, read-only site, cancellation, room creation, panel assignment, profile update and selective action binding';
 }catch(e){log.textContent='FAIL '+e.message}
 await fetch('/result',{method:'POST',body:log.textContent});
}
