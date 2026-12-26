// Copyright (c) 2026 Neil Colvin. See LICENSE.
// Run from the project root. Optional input is a filtered installer snapshot, never a credentials file.
const fs=require('fs'), vm=require('vm'), assert=require('assert').strict;
const script=fs.readFileSync('Installer/Setup.html','utf8').split('<script>')[1].split('</script>')[0];
const node={innerHTML:'',querySelector:()=>({})};
const document={querySelector:()=>node,getElementById:()=>node,addEventListener(){}};
const snapshot=process.argv[2]?JSON.parse(fs.readFileSync(process.argv[2],'utf8')):null;
const context={console,document,location:{hash:'',protocol:'file:'},addEventListener(){},scrollTo(){},TextDecoder,assert,snapshot};
vm.runInNewContext(script+';\n('+test.toString()+')()',context).catch(e=>{console.error(e.message);process.exitCode=1});
async function test(){
 assert.equal(inputHistory({}),'');
 assert.ok(inputHistory({recent:[]}).includes('No inputs reported'));
 const history=inputHistory({recent:['IP35/RF05 K15+ pass <test>']});
 assert.ok(history.includes('K15+ pass &lt;test&gt;')&&!history.includes('<test>'));
 home={rooms:[]}; const expected={target:55,operation:'menuButton:right',arguments:{action:'Pulse'}};
 const testRows=['Matched','Extras','Moved','Missing','Changed','Ambiguous','Untracked','Hidden','Complex','Duplicate','Unavailable','Unknown']
 .map((status,i)=>({event:'controlRight'+i,status,expected:status==='Untracked'?null:expected,current:status==='Missing'?[]:[expected,{...expected,operation:'<markup>'}]}));
 const reportHtml=bindingReport({id:5},{location:9},testRows);
 assert(reportHtml.includes('Restore selected')&&reportHtml.includes('Save selected originals')&&reportHtml.includes('Needs review'));
 assert(reportHtml.includes('replace step 2')&&!reportHtml.includes('<markup>'));
 assert.equal((reportHtml.match(/data-decision=/g)||[]).length,4);
 assert.equal((reportHtml.match(/selected>Leave unchanged/g)||[]).length,2);
 assert.equal((reportHtml.match(/type="checkbox"/g)||[]).length,2);
 assert(!reportHtml.includes(' checked'));
 assert(bindingReport({id:5},{location:9},[]).includes('No saved commands'));
 console.log('PASS binding report status, escaping, action eligibility and safe defaults');
 const panel={kind:'Touchpanel',address:'192.0.2.10',ipId:'39',state:'Ready',profileJson:templates['752']};
 const child={location:9,childId:82,label:'Room <1>',source:'Player',devices:[42],panels:[panel]};
 const platform={revision:'r1',rooms:[child,{...child,location:11,childId:83,panels:[]},
  {...child,location:12,childId:84,panels:[{...panel,ipId:'40',kind:'TSR-310',address:'192.0.2.11',profileJson:templates['310']}]},
  {...child,location:13,childId:null,issue:'Check child identity'}],unmatched:[88]};
 home=snapshot||{rooms:[],drivers:[{id:76,model:'Touchpanel Direct',version:'6',platform,values:{}}]};
 site={index:0,name:'Lab',host:'192.0.2.254'};
 entries=catalogue(home);
 const html=choose();
 if(!snapshot){
  assert.equal(entries.length,2);assert.equal(entries[1].type,'310');
  for(const s of ['Room &lt;1&gt;','No panel assigned','Check child identity','unmatched child IDs 88'])assert(html.includes(s),s);
 }
 assert(entries.length>0);
 if (!snapshot) {
  const rfHome=copy(home);
  const rfChild=rfHome.drivers[0].platform.rooms[1];
  rfChild.panels=['05','06'].map(rfId=>({kind:'TSR-302',rfId,address:'192.0.2.34',ipId:'35',profileJson:templates['302']}));
  const pair=catalogue(rfHome).filter(p=>p.type==='302');
  assert.equal(pair.length,2);
  openProfile(pair[1].value,pair[1],'302');
  profile.Name='Other RF remote';
  assert.equal(draft().platformEdit.rfId,'06');
  assert.equal(draft().platformEdit.ipId,'35');
  console.log('PASS RF profile edit targets one gateway and remote');
  const current = copy(entries[0]);
  current.d.compatible = true;
  current.d.version = '0.1.000.0013';
  const writableDriver = {...current.d,platform:{...current.d.platform,unmatched:[]}};
  site.enableCommissioning = true;
  const basic = eventVisibility(writableDriver,{...child,eventMode:'basic'});
  assert(basic.includes('data-do="advanced:') && !basic.includes('data-do="basic:'));
  const advanced = eventVisibility(writableDriver,{...child,eventMode:'advanced'});
  assert(advanced.includes('data-do="basic:') && !advanced.includes('data-do="advanced:'));
  assert(eventVisibility(writableDriver,child).includes('Existing programming'));
  site.enableCommissioning = false;
  assert(!eventVisibility(writableDriver,child));
  console.log('PASS room visibility choices and read-only guard');
  const peers = current.d.platform.rooms.find(r=>r.childId===current.childId).panels;
  const single = {Version:1,Name:'Saved',Sources:[{Slot:1,Bank:1}],Bindings:[{Input:'D301',Press:'Right'}]};
  peers.push({...peers[0],ipId:'61',address:'192.0.2.21'});
  openProfile(single,current,current.type);
  assert(sources().includes('data-do="addSource"'));
  for(let i=2;i<=9;i++){
   await command('addSource');
   profile.Sources[i-1].Name='Player '+i;
  }
  assert.equal(profile.Sources[8].Bank,9);
  assert.equal(checkProfile().length,0,checkProfile().join(','));
  profile.Sources[8].ControlOnly=true;
  profile.Sources[8].PageJoin=209;
  peers[0].profileJson=str(profile);
  openProfile(single,{...current,ipId:'61'},current.type);
  assert(!sources().includes('data-do="addSource"'));
  assert(sources().includes('data-do="useSource9"'));
  await command('useSource9');
  assert.deepEqual(profile.Sources[1],{Slot:9,Name:'Player 9',Bank:9,ControlOnly:true});
  assert(checkProfile().some(e=>e.includes('Controls only')));
  profile.Sources[1].PageJoin=509;
  assert.equal(checkProfile().length,0,checkProfile().join(','));
  assert(!sources().includes('data-do="useSource9"'));
  console.log('PASS saved platform expansion and secondary panel bank reuse with independent joins');
 }
 const original=str(home);
 for(const e of entries){
  assert(html.includes('Child '+e.childId));
  openProfile(e.value,e,e.type);
  assert.equal(str(envelope()),'{}');
  const problems=checkProfile();
  assert.equal(problems.length,0,problems.join(', ').slice(0,240));
  assert(buttons().includes('Map the controls'));assert(review().includes('Review the installation'));
  profile.Name='Offline change';
  const plan=draft(),edit=plan.platformEdit;
  assert.equal(plan.schema,'TouchpanelDirect.platform-edit.v1');
  assert.equal(edit.childId,e.childId);assert.equal(edit.location,e.room.RoomId);
  assert.equal(edit.ipId,e.ipId);assert.equal(edit.parentId,e.d.id);assert.equal(parse(edit.profileJson).Name,profile.Name);
  assert(!('build37' in plan));assert(!str(plan).includes('PanelSetup'));
  assert.equal(str(home),original);
  api=async()=>{const h=copy(home);for(const d of h.drivers)for(const r of d.platform.rooms)for(const p of r.panels)p.state='Waiting';return h};
  await verifyCurrent();
  api=async()=>{const h=copy(home);h.drivers[0].platform.revision+='x';return h};
  await assert.rejects(verifyCurrent(),/changed in Home/);
 }
 console.log('PASS',snapshot?'saved processor snapshot':'fixture',entries.length,'profiles, room identity, no-op, validation, targeted draft and stale revision rejection');
}