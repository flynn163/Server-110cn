'use strict';
const {createApp,ref,computed,onMounted} = Vue;
const {tags,slots,job,amp,labels,canOperate,parse,int,request,verifyTarget,craftText,itemGrant,loadout,classify,journal,pending} = GM110;
const pages = [
  ['home','角色总览','M3 20v-2a6 6 0 0 1 6-6h3a6 6 0 0 1 6 6v2M15 6a4 4 0 1 1-8 0 4 4 0 1 1 8 0M19 8h4m-2-2v4'],
  ['give','物品发放','M3 8h18v4H3zM5 12v9h14v-9M12 8v13M12 8c-1-8-10-6-6-2 1 1 3 2 6 2 1-8 10-6 6-2-1 1-3 2-6 2'],
  ['money','点券与金币','M20 7H4a2 2 0 0 1 0-4h13v4M2 5v14a2 2 0 0 0 2 2h16v-5M20 7v4M22 11h-6a2.5 2.5 0 0 0 0 5h6zM17 13.5h.1'],
  ['kit','一键毕业','M12 2l8 3v7c0 4-4 8-8 10-4-2-8-6-8-10V5zM8 11l3 3 5-6'],
  ['items','物品编辑','M3 4h7v7H3zM14 4h7v7h-7zM3 15h7v6H3zM14 21l1-3 5-5 2 2-5 5z'],
  ['quest','任务管理','M5 4h14v17H5zM9 2h6v4H9zM8 11l2 2 5-5M8 17h8'],
  ['history','操作记录','M3 12a9 9 0 1 1 2 6M3 5v7h6M12 7v6l4 2']
];
const colors=['普通','高级','稀有','神器','史诗','勇者','传说','神话'];
const fmt=n=>n==null?'—':Number(n).toLocaleString('zh-CN');
const time=ts=>new Date(ts).toLocaleString('zh-CN',{hour12:false});
const locNames={0:'背包',2:'个人仓库',3:'穿戴中',7:'快捷栏',12:'账号仓库',44:'账号材料',45:'共用材料',46:'护石',47:'未央',49:'扩展仓库'};
const defaultCraft=()=>({reinforcement:0,forge:0,amplificationType:0,amplificationValue:1,qualityPercent:100});
const presetIds=[101001075,100090827,100190750,100140804,100240752,100290786,100313427,100301703,100323297,100345839,100353982,100390894];
const weapons=[101001075,102010879,104000854,106030905,108000797,104000854,109000751,102010879,106030905,101011250,106040778,101031118,101031118,114000449,108000797,116000339,117010194];
const editorTabs=['背包','仓库','宠物','装扮','已穿戴'];
const notice=(e)=>e.message||String(e);
const craftPanel={props:['value','weapon'],template:'#craft-panel'};
createApp({
  components:{craftPanel},
  setup(){
    const status=ref({}),roles=ref([]),online=ref([]),ins=ref(null),selected=ref(null),search=ref(''),onlyOnline=ref(false);
    const page=ref('home'),busy=ref(false),refreshing=ref(false),loading=ref(false),error=ref(''),detailError=ref(''),info=ref('');
    const onlineKnown=ref(false),lastSync=ref(null),chapters=ref([]),chapter=ref(''),records=ref([]),dialog=ref(null),confirm=ref(false);
    const target=computed(()=>roles.value.find(r=>r.characterId===selected.value));
    const onMap=computed(()=>new Map(online.value.filter(r=>r.characterId).map(r=>[r.characterId,r])));
    const currentOnline=computed(()=>onMap.value.get(selected.value));
    const visible=computed(()=>roles.value.filter(r=>(!onlyOnline.value||onMap.value.has(r.characterId))&&
      [r.name,r.characterId,r.account,job(r.job)].join(' ').toLowerCase().includes(search.value.trim().toLowerCase())));
    const ready=computed(()=>canOperate(status.value));
    const pendingNum=computed(()=>records.value.filter(pending).length);
    const heading=computed(()=>pages.find(p=>p[0]===page.value)[1]);
    const category=ref(''),term=ref(''),tag=ref(''),rarity=ref(-1),minimum=ref(''),results=ref([]),total=ref(0),offset=ref(0),looking=ref(false);
    const item=ref(null),count=ref(1),craft=ref(defaultCraft()),currency=ref('credit'),amount=ref(''),sender=ref('运营中心'),mailTitle=ref('');
    const plan=ref({}),resolved=ref([]),planName=ref(''),defaults=ref([]),preset=ref(''),kitStats=ref(defaultCraft());
    const container=ref('背包'),filter=ref(''),picked=ref(null),change=ref({}),reason=ref('');
    let serial=0,findSerial=0,inspectSerial=0,planSerial=0;
    async function api(path, body, raw=false) {
      if(location.protocol==='file:')throw Error('请使用 110CN GM 启动入口连接管理后台');
      const ctrl=new AbortController(), timer=setTimeout(()=>ctrl.abort(),45000);
      try{
        const response=await fetch('/api/s9a1/'+path,{method:body?'POST':'GET',cache:'no-store',redirect:'error',
          signal:ctrl.signal,headers:body?{'Content-Type':'application/json','X-GM-Token':status.value.token}:{},
          body:body?JSON.stringify(body):undefined});
        const data=parse(await response.text());
        if(raw)return [response.ok,data];
        if(!response.ok)throw Error(data.error||'接口暂不可用');
        return data;
      }finally{clearTimeout(timer)}
    }
    function tell(msg){info.value=msg}
    function fail(e){error.value=notice(e)}
    function historyRead(){try{records.value=journal(localStorage).filter(r=>r.db===status.value.databaseId)}catch(e){fail(e)}}
    function go(id) {
      if(busy.value||dialog.value)return;
      page.value=id; error.value='';info.value='';
      if(id==='give'&&!results.value.length)lookup(0);
      if(id==='kit'&&!plan.value.weapon)newPlan();
      if(id==='history')historyRead();
      if(['items','home'].includes(id))inspect();
    }
    function select(id){
      if(busy.value||dialog.value||id===selected.value)return;
      selected.value=id;
      info.value='';error.value='';ins.value=null;chapter.value='';item.value=null;amount.value='';
      picked.value=null;reason.value='';plan.value={};resolved.value=[];preset.value='';planName.value='';
      if(page.value==='kit')newPlan();
      inspect();
    }
    async function inspect(){
      const ch=target.value,n=++inspectSerial;
      detailError.value='';picked.value=null;ins.value=null;loading.value=false;
      if(!ch||!ready.value)return;
      loading.value=true;
      try{
        const data=await api('characters/'+ch.characterId+'/inspect');
        if(n!==inspectSerial)return;
        if(data.characterId!==ch.characterId||data.account!==ch.account)throw Error('角色归属变化，请刷新名单');
        ins.value=data;
      }catch(e){if(n===inspectSerial)detailError.value=notice(e)}
      finally{if(n===inspectSerial)loading.value=false}
    }
    async function refresh(){
      if(busy.value||refreshing.value||dialog.value)return;
      const n=++serial,old=target.value,was=status.value;
      refreshing.value=true;error.value='';info.value='';onlineKnown.value=false;
      try{
        const s=await api('status');
        if(s.clientVersion!=='110')throw Error('请连接 110CN 专用管理后台');
        status.value=s;
        if(s.sourceIdentity!==was.sourceIdentity||s.databaseId!==was.databaseId){
          findSerial++;planSerial++;results.value=[];resolved.value=[];item.value=null;plan.value={};selected.value=null;
        }
        historyRead();defaults.value=JSON.parse(localStorage.getItem('gm110:plans:'+s.sourceIdentity)||'[]');
        const [directory,active,quests]=await Promise.allSettled([api('characters'),api('online'),api('quest-chapters')]);
        if(n!==serial)return;
        if(directory.status!=='fulfilled'||directory.value.status!=='Ready')throw Error(directory.reason?.message||s.storageError||'暂时无法读取角色列表');
        onlineKnown.value=active.value?.online===true;
        online.value=active.value?.players||[];chapters.value=quests.value?.enabled?quests.value.chapters:[];
        roles.value=directory.value.characters.slice().sort((a,b)=>Number(onMap.value.has(b.characterId))-Number(onMap.value.has(a.characterId))||a.characterId-b.characterId);
        if(target.value&&target.value.account===old?.account&&target.value.name===old?.name)await inspect();
        else {selected.value=null; select(roles.value[0]?.characterId??null)}
        lastSync.value=new Date().toLocaleTimeString('zh-CN',{hour12:false});
        if(page.value==='give')lookup(0);
      }catch(e){
        status.value={};roles.value=[];online.value=[];ins.value=null;records.value=[];selected.value=null;
        fail('连接失败 · '+notice(e));
      }finally{refreshing.value=false}
    }
    async function lookup(start=0){
      const n=++findSerial;
      looking.value=true;error.value='';offset.value=start;
      const query=new URLSearchParams({q:term.value.trim(),kind:category.value,tag:tag.value,rarity:rarity.value,minLevel:minimum.value||0,
        offset:start,limit:24,sort:category.value==='equipment'?'-level':'name',real:1});
      try{const data=await api('items?'+query);if(n===findSerial){results.value=data.items;total.value=data.total}}
      catch(e){if(n===findSerial){results.value=[];total.value=0;fail(e)}}finally{if(n===findSerial)looking.value=false}
    }
    function choose(row){item.value=row;count.value=1;craft.value=defaultCraft();error.value=''}
    function chooseType(kind){category.value=kind;tag.value='';lookup(0)}
    function useForKit(row){
      if(!plan.value.weapon)newPlan();
      plan.value[row.tag]={...craft.value,id:row.itemId};
      go('kit');resolveKit();
    }
    function newPlan(){
      preset.value='';planName.value='';
      kitStats.value={qualityPercent:100,reinforcement:15,forge:8,amplificationType:4,amplificationValue:1};
      plan.value=Object.fromEntries(slots.map((k,i)=>[k,{id:i?presetIds[i]:weapons[target.value?.job]||presetIds[0],...kitStats.value}]));
      resolveKit();
    }
    function applyStats(){for(const k of slots)Object.assign(plan.value[k],kitStats.value);tell('已套用至全部位，锻造仅用于武器')}
    function savePlan(){
      try{
        const name=planName.value.trim();
        if(!name||name.length>32)throw Error('请填写 1–32 字的方案名');
        loadout(status.value,{...target.value,level:110},plan.value,resolved.value);
        const next=defaults.value.filter(p=>p.name!==name);
        if(next.length>=30)throw Error('本机最多保存 30 套方案');
        const copy=JSON.parse(JSON.stringify({name,rows:plan.value}));
        next.push(copy);localStorage.setItem('gm110:plans:'+status.value.sourceIdentity,JSON.stringify(next));
        defaults.value=next;preset.value=name;tell('方案已保存在本机');
      }catch(e){fail(e)}
    }
    function loadPlan(){
      const saved=defaults.value.find(x=>x.name===preset.value);
      if(!saved){newPlan();return}
      planName.value=saved.name;plan.value=JSON.parse(JSON.stringify(saved.rows));resolveKit();
    }
    const resolveOne=k=>resolved.value.find(x=>x.itemId===plan.value[k]?.id&&x.tag===k);
    async function resolveKit(){
      const n=++planSerial;resolved.value=[];error.value='';
      try{
        const ids=slots.map(k=>int(plan.value[k].id,3,4294967295,tags[k]+'编号'));
        const data=await api('items/resolve',{ids});if(n!==planSerial)return;
        resolved.value=data.items;
        if(slots.some(k=>!resolveOne(k)))throw Error('请核对标红的装备编号和部位');
      }catch(e){if(n===planSerial)fail(e)}
    }
    const owned=computed(()=>{
      const d=ins.value;if(!d)return [];
      const rows=container.value==='已穿戴'?d.worn:container.value==='仓库'?d.cargoItems:container.value==='背包'?d.bagItems:
        (d.specialItems||[]).filter(x=>container.value==='装扮'?x.kind==='Avatar':x.kind!=='Avatar');
      return (rows||[]).filter(x=>(x.name+' '+x.templateId).toLowerCase().includes(filter.value.trim().toLowerCase()));
    });
    const actions=computed(()=>{
      const x=picked.value;if(!x||x.locked||container.value==='已穿戴'||ins.value?.online||!ins.value?.revision)return [];
      const out=[];
      if(x.kind==='Avatar'?x.location!==1:['Pet','PetArtifact'].includes(x.kind)?x.location!==7:![0,2,7,12,49].includes(x.location))return [];
      if(x.kind==='Stackable')out.push(['Count','调整数量']);
      if(['Weapon','Equipment'].includes(x.kind))out.push(['Craft','修改打造']);
      if(x.kind==='Pet')out.push(['Satiety','调整饱食度']);
      if(out.length||x.firstSlot!=null&&x.lastSlot!=null)out.push(['Move','移动至空格']);
      return out;
    });
    function pick(x){
      picked.value=x;reason.value='';
      change.value={action:actions.value[0]?.[0]||'',count:x.count,reinforcement:x.reinforcement,forge:x.forge,
        amplificationType:x.amplificationType,amplificationValue:x.amplificationValue||1,satiety:x.satiety,destinationSlot:''};
    }
    function itemChange(ch){
      const x=picked.value,d=ins.value,c=change.value;
      if(!x||!d||!actions.value.some(a=>a[0]===c.action)||!reason.value.trim())throw Error('请选择可编辑的物品并填写变更原因');
      const edit={action:c.action,instanceId:x.instanceId.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/,'$1-$2-$3-$4-$5'),
        templateId:x.templateId,location:x.location,slot:x.slot,revision:String(d.revision),accountRevision:String(d.accountRevision)};
      let summary='';
      if(c.action==='Count'){edit.count=int(c.count,1,x.stackLimit,'数量');summary='数量 '+x.count+' → '+edit.count}
      if(c.action==='Move'){
        edit.destinationSlot=int(c.destinationSlot,x.firstSlot??0,x.lastSlot??65535,'格位');
        if(edit.destinationSlot===x.slot)throw Error('请选择其他空格位');
        summary='格位 '+x.slot+' → '+edit.destinationSlot;
      }
      if(c.action==='Satiety'){edit.satiety=int(c.satiety,0,100,'饱食度');summary='饱食度 '+x.satiety+' → '+edit.satiety}
      if(c.action==='Craft'){
        edit.reinforcement=int(c.reinforcement,0,31,'强化或增幅等级');edit.forge=x.kind==='Weapon'?int(c.forge,0,8,'锻造'):0;
        edit.amplificationType=int(c.amplificationType,0,4,'增幅属性');
        edit.amplificationValue=edit.amplificationType?int(c.amplificationValue,1,65535,'红字数值'):0;
        summary=craftText(edit);
      }
      return request(status.value,ch,'maintenance',{kind:'EditItem',reason:reason.value.trim(),itemEdit:edit},x.name+' #'+x.templateId+' · '+summary);
    }

    const quest=computed(()=>chapters.value.find(c=>c.key===chapter.value));
    function preview(){
      error.value='';info.value='';
      try{
        const ch=target.value,s=status.value;
        if(!ch||!ready.value||refreshing.value)throw Error('请刷新后选择目标角色');
        let rows=[];
        switch(page.value){
          case 'give':{
            const x=item.value,b=itemGrant(x,count.value,craft.value);
            rows.push(request(s,ch,'grant',{...b,sender:sender.value.trim(),title:mailTitle.value.trim()},
              x.name+' #'+x.itemId+' × '+b.count+(x.kind==='equipment'?' · '+craftText(b):'')));break;
          }
          case 'money':{
            const credit=currency.value==='credit';
            rows.push(request(s,ch,credit?'credit':'grant',credit?{amount:amount.value}:{templateId:0,count:0,gold:amount.value},
              (credit?'账号点券 +':'角色邮件金币 +')+fmt(amount.value)));break;
          }
          case 'kit':rows=loadout(s,ch,plan.value,resolved.value);break;
          case 'items':rows.push(itemChange(ch));break;
          case 'quest':rows.push(request(s,ch,'quest-chapter',{chapterKey:chapter.value},quest.value?.label+' · '+quest.value?.summary));break;
          default:return;
        }
        confirm.value=false;dialog.value={rows};
      }catch(e){fail(e)}
    }
    function resume(row){
      try{
        const rows=records.value.filter(r=>pending(r)&&r.account===row.account&&r.body.characterId===row.body.characterId);
        rows.forEach(r=>verifyTarget(r,status.value,target.value));
        confirm.value=false;dialog.value={rows,retry:true};error.value='';info.value='';
      }catch(e){fail(e)}
    }
    async function submit(){
      if(busy.value||!confirm.value||!dialog.value)return;
      const {rows,retry}=dialog.value;
      busy.value=true;dialog.value=null;confirm.value=false;error.value='';info.value='';
      try{
        await navigator.locks.request('gm110-operator',async()=>{
          const s=await api('status'),directory=await api('characters');
          const ch=directory.characters.find(c=>c.characterId===selected.value);
          if(directory.status!=='Ready'||!ch||ch.level!==target.value?.level)throw Error('角色状态已变化，请刷新');
          rows.forEach(r=>verifyTarget(r,s,ch));
          if(s.token!==status.value.token)throw Error('管理后台已重启，请刷新');
          if(!retry)journal(localStorage,rows);
          let okCount=0;
          for(const r of rows){
            const saved=journal(localStorage).find(x=>x.body.requestId===r.body.requestId);
            if(!saved||saved.status!==r.status)throw Error('操作记录已变化，请刷新核对');
            journal(localStorage,[],{...r,status:r.status==='queued'?'queued':'unknown'});
            tell('正在提交 '+(okCount+1)+' / '+rows.length);
            const [ok,v]=await api(r.kind,r.body,true);
            const result=classify(r,ok,v);
            const detail=result==='confirmed'?(v.messageId?'邮件 #'+v.messageId:v.currentCera!=null?'余额 '+fmt(v.currentCera):
              v.clearedQuests!=null?'清理前置 '+v.clearedQuests+' 条'+(v.preservedQuests?.length?' · 保留未清理任务 '+v.preservedQuests.length+' 条':''):
              v.result?.summary||'已回读'):v.error||labels[result];
            journal(localStorage,[],{...r,status:result,detail});
            if(result!=='confirmed')throw Error(labels[result]+' · '+detail+'。请查看操作记录');
            okCount++;
            tell('已确认 '+okCount+' / '+rows.length+' · '+detail);
          }
          if(page.value==='money')amount.value='';
          if(page.value==='give')item.value=null;
        });
      }catch(e){info.value='';fail(notice(e)+' · 如有待核对请求，请沿用原编号处理')}
      finally{busy.value=false;historyRead();await inspect()}
    }
    function archive(row){
      if(!window.confirm('已对照服务端记录和角色实际资产核实结果？此操作只结束本机跟踪，不会撤销已提交的变更。未核实就重新发放可能导致重复。'))return;
      navigator.locks.request('gm110-operator',()=>{
        try{
          const actual=journal(localStorage).find(x=>x.body.requestId===row.body.requestId);
          if(actual?.status!==row.status)throw Error('操作记录已更新，请重新核对');
          journal(localStorage,[],{...row,status:'archived',detail:'人工结束跟踪 · '+(row.detail||labels[row.status])});
        }catch(e){fail(e)}finally{historyRead()}
      });
    }
    function switchTab(t){container.value=t;picked.value=null;filter.value=''}
    onMounted(()=>{
      window.addEventListener('storage',e=>{if(e.key===GM110.storageKey)historyRead()});
      refresh();
    });
    return {pages,page,heading,go,status,refresh,refreshing,busy,ready,error,detailError,info,lastSync,roles,onlineKnown,online,onMap,currentOnline,
      search,onlyOnline,visible,selected,select,target,loading,ins,inspect,fmt,time,job,locNames,colors,tags,amp,slots,category,term,tag,rarity,minimum,results,total,
      offset,looking,lookup,chooseType,choose,item,craft,count,sender,mailTitle,useForKit,currency,amount,plan,kitStats,preset,defaults,planName,
      savePlan,loadPlan,newPlan,applyStats,resolveKit,resolveOne,editorTabs,container,switchTab,filter,owned,picked,pick,actions,change,reason,
      chapters,chapter,quest,records,pendingNum,labels,pending,resume,archive,preview,dialog,confirm,submit,titles:GM110.title,craftText};
  }
}).mount('#desk');
