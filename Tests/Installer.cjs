// Run with Node from the project root. No live connection.
const fs=require("fs"),vm=require("vm"),assert=require("assert"),path=require("path");
const html=fs.readFileSync("Installer/Setup.html","utf8");
const js=html.split("<script>")[1].split("</script>")[0];
const node={innerHTML:'',querySelector:()=>({})},document={querySelector:()=>node,getElementById:()=>node,addEventListener(){}};
const sandbox={projectFiles:process.argv.slice(2),console,document,location:{hash:'',protocol:'file:'},addEventListener(){},scrollTo(){},TextDecoder,assert,fs,Buffer};
vm.runInNewContext(js+';\n('+test.toString()+')().catch(e=>{console.error(e);fail()})',Object.assign(sandbox,{fail(){process.exitCode=1}}));
async function test(){
 const platform={revision:"v1",unmatched:[],rooms:["302","310","752","752"].map((type,i)=>({
   childId:90+i,location:100+i,label:"Test "+i,source:"Player",panels:[{
    kind:["TSR-302","TSR-310","Touchpanel","Go"][i],ipId:String(35+i),rfId:i?undefined:"05",
    project:i===3?"TabletA":"",address:"192.0.2."+(22+i),profileJson:str(templates[type])}]
 }))};
 const initial=str(platform);
 home={rooms:[],drivers:[{id:1,model:"Touchpanel Direct",compatible:true,version:"1.1.000.0151",values:{},platform}]};
 assert.deepEqual(catalogue({drivers:[{model:"Other",values:{}}]}),[]);
 entries=catalogue(home);assert.equal(entries.length,4);
 for(const e of entries){
  openProfile(e.value,e,e.type);
  assert.equal(str(envelope()),"{}");assert.equal(checkProfile().length,0,checkProfile().join(","));
  const prior=profile.ControlOfflineJoin;
  profile.ControlOfflineJoin=890;assert.deepEqual(checkProfile(),[]);assert(str(envelope()).includes("ControlOfflineJoin"));
  for(const bad of [17229,32769,-1,profile.MainJoin].filter(Boolean)){
   profile.ControlOfflineJoin=bad;assert(checkProfile().length>0);
  }
  if(prior===undefined)delete profile.ControlOfflineJoin;else profile.ControlOfflineJoin=prior;
  const before=parse(e.value);profile.Name="Changed";const update=envelope();
  assert.equal(Object.keys(update).join(),e.path);
  assert.equal(update.PlatformProfile.childId,e.childId);
  assert.equal(parse(update.PlatformProfile.profileJson).Name,"Changed");
  assert.equal(str(platform),initial);assert.equal(str({...profile,Name:before.Name}),str(before));
  assert(buttons().includes("Map the controls"));assert(review().includes("Review the installation"));
 }
 console.log("PASS four platform panel types, targeted edits, unchanged siblings and no-op detection");
 site={index:0};const previous=api;api=async()=>copy(home);await verifyCurrent();
 api=async()=>{const h=copy(home);h.drivers[0].platform.revision="v2";return h};
 await assert.rejects(verifyCurrent(),/changed in Home/);api=previous;
 console.log("PASS stale configuration export rejected");
 for(const [kind,value] of Object.entries(templates)){
  openProfile(value,null,kind);room={RoomLabel:"Example",RoomId:"1",RemoteIds:"05",SourceName:"Apple TV",IpId:"36",Address:"192.0.2.12"};
  assert.equal(checkProfile().length,0,checkProfile().join(","));
  profile.Bindings.push(profile.Bindings[0]);assert(checkProfile().length>0)
 }
 console.log("PASS three starter layouts and duplicate join rejection");
 // Isolate the scanner from the container reader with a synthetic Contents stream.
 const previousReader=readProject;
 try{
   readProject=bytes=>({files:[{name:"Contents"}],read:()=>bytes});
   const label="Indirect Graphics Path Serial Join",key="SerialGraphicsJoin";
   const field=(j,n=j.length,k=key.length)=>label+String.fromCharCode(n)+j+String.fromCharCode(k)+key+"\x00";
   const sample=field("2120")+field("65535")+field("0")+field("65536")+field("31",1)+field("77",2,2)+field("19").replace("SerialGraphicsJoin","SerialGraphiczJoin");
   const found=scanVT(Buffer.from(sample,"latin1")).list;
   assert.equal(found.size,2);
   assert.equal(found.get("S2120"),label);
   assert.equal(found.get("S65535"),label);
   console.log("PASS indirect graphics serial joins and length/range rejection");
 }finally{readProject=previousReader}
 for(const file of projectFiles){
   const scan=scanVT(fs.readFileSync(file));
   assert(scan.list.size>10);
   console.log('PASS .vtp scan',scan.model,scan.list.size);
 }
 openProfile(copy(templates['752']),null,'Go');
 room={Project:'TabletA',RoomLabel:'Example',RoomId:'19',SourceName:'Player',IpId:'39',Address:'192.0.2.23'};
 assert.deepStrictEqual(Array.from(checkProfile()).length,0);
 assert.equal(envelope().PanelEntry.Kind,'Go');
 assert.equal(envelope().PanelEntry.Project,'TabletA');
 assert.equal(envelope().PanelEntry.Room,19);
 assert(!('build37' in draft()));
 room.Project='../bad';assert(checkProfile().some(x=>x.includes('Go project')));
 console.log('PASS new Go project assignment and path rejection');
 const p={schema:"TouchpanelDirect.design.v1",processor:null,rooms:[]};
 for(let i=0;i<9;i++){
  const r=newRoom({name:"Room "+(i+1),id:100+i});
  r.panels.push({kind:"310",layout:"Common media",id:String(30+i),address:"192.0.2."+(10+i)});
  for(let j=0;j<9;j++)r.devices.push({name:"Player "+i+"-"+j,homeId:1000+10*i+j,label:"Source "+j,role:"Source",model:"Family "+((i+j)%5)});
  p.rooms.push(r);
 }
 assert.equal(designErrors(p).length,0);
 assert.equal(new Set(p.rooms.flatMap(r=>r.devices.map(d=>d.homeId))).size,81);
 assert.equal(limits({rooms:[{name:"Test",devices:Array(33).fill({role:"Source"})}]}).length,1);
 assert.deepEqual(limits(p),[]);
 openProfile({Version:1,Name:'Independent controls',Sources:[{Slot:1,Bank:3}],Bindings:[{Input:'D301',Press:'Right'}]},null,'752');
 room={RoomLabel:'Lab',RoomId:'1',SourceName:'Player 1',IpId:'35',Address:'192.0.2.10'};
 for(let i=2;i<=32;i++){
  profile.Sources.push({Slot:i,Bank:nextBank(profile.Sources,i),Name:'Player '+i});
 }
 assert.equal(new Set(profile.Sources.map(s=>s.Bank)).size,32);
 assert.equal(checkProfile().length,0,checkProfile().join(', '));
 assert(sources().includes('data-bind="s.31.Bank"'));
 assert.equal((controlSet({Bank:32},1,false).match(/<option /g)||[]).length,33);
 assert(controlSet({Bank:32},1,false).includes('value="32" selected'));
 assert(controlSet({Bank:1},1,true).includes('disabled'));
 assert.deepEqual([panelIds[0],panelIds[panelIds.length-1],panelIds.length],['03','FE',252]);
 room.RemoteIds='05,06';
 assert.equal((remotePicker().match(/data-remove-rf/g)||[]).length,2);
 for(const invalid of [33,-1,2.5]){
  profile.Sources[31].Bank=invalid;
  assert(checkProfile().some(e=>e.includes('slot or control set')));
 }
 console.log('PASS unique banks through 32, slot collisions, invalid bank rejection');
 project=copy(p);assert(design().includes("81 devices"));
 project.rooms[3].devices.pop();assert.equal(project.rooms[0].devices.length,9);
 project.rooms[3].panels[0].id=project.rooms[1].panels[0].id;assert(designErrors(project).length);
 console.log("PASS planner 9 rooms, 9 panels, 81 unique devices, independent lists, duplicate IP ID rejected, platform capacity checked");
 const multi=copy(p);
 multi.rooms[0].panels=[{kind:'302',layout:'Handset',gatewayId:'81',address:'192.0.2.181',id:'05'}];
 multi.rooms[1].panels=[{kind:'302',layout:'Handset',gatewayId:'82',address:'192.0.2.182',id:'05'}];
 assert.deepEqual(designErrors(multi),[]);
 multi.rooms[1].panels.push({...multi.rooms[0].panels[0],id:'06'});
 assert.deepEqual(designErrors(multi),[]);
 multi.rooms[1].panels[1].id='05';
 assert(designErrors(multi).length);
 multi.rooms[1].panels[1].id='07';
 multi.rooms[1].panels[1].address='192.0.2.183';
 assert(designErrors(multi).length);
 console.log('PASS offline design shares gateways across rooms and rejects ambiguous RF identities');
}
