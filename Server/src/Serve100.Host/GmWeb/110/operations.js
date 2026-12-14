'use strict';
// 110CN operator intents. Stored records never contain the session token.
const GM110 = (() => {
  const tags = {weapon:'武器',coat:'上衣',shoulder:'头肩',pants:'下装',waist:'腰带',shoes:'鞋',wrist:'手镯',
    amulet:'项链',ring:'戒指',support:'辅助装备','magic stone':'魔法石',earring:'耳环'};
  const slots = Object.keys(tags);
  const jobs = ['男鬼剑士','女格斗家','男神枪手','女魔法师','男圣职者','女神枪手','暗夜使者','男格斗家','男魔法师',
    '黑暗武士','缔造者','女鬼剑士','守护者','魔枪士','女圣职者','枪剑士','弓箭手'];
  const amp = ['无','体力','精神','力量','智力'];
  const job = id => jobs[id] || '职业 ' + id;
  const title = {grant:'邮件发放',credit:'点券充值','quest-chapter':'主线定位',maintenance:'物品编辑'};
  const labels = {new:'待发送',unknown:'待核对',queued:'排队中',confirmed:'已确认',rejected:'已拒绝'};
  const storageKey = 'gm110:operator:v1';
  function requireThat(value, message) { if (!value) throw Error(message); }
  function int(n, low, high, label) {
    requireThat(Number.isSafeInteger(n) && n>=low && n<=high, label+'须为 '+low+' 到 '+high+' 的整数');
    return n;
  }
  function parse(text) {
    // The ASP.NET JSON serializer emits unquoted Int64 values. Only touch number tokens, never mail text.
    return JSON.parse(text.replace(/"(?:[^"\\]|\\.)*"|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/g, part =>
      /^-?\d{16,}$/.test(part) && !Number.isSafeInteger(Number(part)) ? '"'+part+'"' : part));
  }
  function canOperate(s) {
    return s?.clientVersion==='110' && s.operatorEnabled===true && s.serverRunning===true &&
      !!s.databaseId && !!s.token && !!s.creditSourceIdentity && !!s.sourceIdentity;
  }
  function source(s, kind) {
    return kind==='credit'||kind==='maintenance' ? s.creditSourceIdentity : s.sourceIdentity;
  }
  function request(state, ch, kind, data, note, uuid=()=>crypto.randomUUID()) {
    requireThat(canOperate(state) && Object.hasOwn(title,kind),'管理后台尚未就绪或版本不符');
    requireThat(ch?.name && ch.account && ch.characterId,'请先选择目标角色');
    const body = {...data,characterId:int(ch.characterId,1,65535,'角色编号'),requestId:uuid(),sourceIdentity:source(state,kind)};
    if(kind==='credit') {
      int(body.amount,1,2147483647,'点券');
      // ValidCredit reserves the first Guid word for the wallet and character.
      body.requestId='3157'+body.characterId.toString(16).padStart(4,'0')+body.requestId.slice(8);
    }
    if(kind==='quest-chapter') requireThat(body.chapterKey,'请选择目标章节');
    if(kind==='grant') {
      // 服务端仅在字段缺省时使用默认值。生成预览时处理，重试沿用已保存的原请求。
      for(const [key,label,limit] of [['sender','发件人',24],['title','邮件标题',120]]) {
        const value=body[key];
        if(value==null || !value.trim()) delete body[key];
        else requireThat(value.length<=limit && !/\p{Cc}/u.test(value),label+'不能超过 '+limit+' 个字符或包含控制字符');
      }
      if(body.templateId===0) {
        int(body.gold,1,999999999,'金币');
        requireThat(body.count===0,'纯金币邮件不能带物品');
      }
    }
    return {kind,body,db:state.databaseId,account:ch.account,name:ch.name,note,at:Date.now(),status:'new'};
  }
  function equipment(item, settings) {
    requireThat(item.kind==='equipment' && !item.mailUnsupportedReason && !item.placeholder,'该装备不能通过普通邮件发放');
    const c = {reinforcement:int(settings.reinforcement,0,31,'强化或增幅等级'),
      qualityPercent:int(settings.qualityPercent,0,100,'品级'), forge:item.tag==='weapon'?int(settings.forge,0,8,'锻造'):0,
      amplificationType:int(settings.amplificationType,0,4,'增幅属性')};
    c.amplificationValue = c.amplificationType ? int(settings.amplificationValue,1,65535,'红字数值') : 0;
    return c;
  }
  function itemGrant(item,count,settings) {
    requireThat(item?.itemId && !item.mailUnsupportedReason && !item.placeholder, item?.mailUnsupportedReason||'无效物品');
    const eq=item.kind==='equipment';
    requireThat(eq || item.kind==='stackable','物品类型不支持普通邮件');
    return {templateId:int(item.itemId,3,4294967295,'物品编号'),
      count:int(count,1,eq?1:Math.min(1000000,item.stackLimit||1),'邮件数量'),...(eq?equipment(item,settings):{})};
  }
  function craftText(c) {
    return [c.amplificationType ? '增幅 +'+c.reinforcement+' · '+amp[c.amplificationType]+' '+c.amplificationValue
      : '强化 +'+c.reinforcement,c.forge?'锻造 +'+c.forge:'',c.qualityPercent?'品级 '+c.qualityPercent+'%':''].filter(Boolean).join(' · ');
  }
  function loadout(state, ch, plan, resolved) {
    requireThat(ch?.level>=110,'整套毕业发放仅用于 110 级角色');
    const ids = new Set();
    return slots.map(tag => {
      const row=plan[tag], item=resolved.find(x=>x.itemId===row?.id);
      requireThat(item && item.tag===tag && !ids.has(item.itemId),tags[tag]+'模板缺失、重复或部位不匹配');
      requireThat(item.level<=ch.level,tags[tag]+'等级超过角色等级');
      ids.add(item.itemId);
      const body=itemGrant(item,1,row);
      return request(state,ch,'grant',{...body,title:'毕业装备 · '+tags[tag]},
        tags[tag]+' · '+item.name+' #'+item.itemId+' · '+craftText(body));
    });
  }
  function classify(r, ok, v) {
    const same = v?.requestId===r.body.requestId;
    if(r.status==='confirmed'||r.status==='rejected') return r.status;
    if(ok && v?.success===true) {
      if(r.kind==='quest-chapter') return v.chapterKey===r.body.chapterKey && v.characterId===r.body.characterId &&
        ['Granted','Unchanged'].includes(v.status)?'confirmed':'unknown';
      if(!same || v.readBack!==true) return 'unknown';
      if(v.queued && v.status==='Queued') return 'queued';
      if(!['Granted','Replay'].includes(v.status) || v.queued) return 'unknown';
      if(r.kind==='grant' && ((!Number.isSafeInteger(v.messageId) && typeof v.messageId!=='string') ||
          !/^[1-9]\d{0,18}$/.test(String(v.messageId)) || BigInt(v.messageId)>9223372036854775807n)) return 'unknown';
      return 'confirmed';
    }
    if(r.status==='new' && ['Rejected','Forbidden'].includes(v?.status)) return 'rejected';
    return r.status==='queued'?'queued':'unknown';
  }
  labels.archived='人工归档';
  const pending = row=>!['confirmed','rejected','archived'].includes(row.status);
  function verifyTarget(row,state,ch) {
    requireThat(Object.hasOwn(title,row.kind) && (row.kind!=='maintenance'||row.body.kind==='EditItem'),'不支持的请求');
    requireThat(canOperate(state) && row.db===state.databaseId && row.body.sourceIdentity===source(state,row.kind),
      '服务器或资源已变化，请回原环境核对');
    requireThat(ch && row.body.characterId===ch.characterId && row.account===ch.account && row.name===ch.name,
      '目标角色已变化，请重新选择');
  }
  function journal(storage, additions=[], update=null) {
    const entries=parse(storage.getItem(storageKey)||'[]');
    requireThat(Array.isArray(entries),'本地请求记录无效');
    if(update) {
      const i=entries.findIndex(r=>r.body.requestId===update.body.requestId);
      requireThat(i>=0 && pending(entries[i]) && JSON.stringify(entries[i].body)===JSON.stringify(update.body),'请求已变化，请刷新');
      entries[i]=update;
    }
    if(additions.length) {
      const first=additions[0];
      requireThat(!entries.some(r=>pending(r)&&r.db===first.db&&r.account===first.account),
        '此账号还有未确认请求，请先到操作记录核对');
      entries.unshift(...additions);
    }
    if(additions.length||update) {
      let done=0;
      storage.setItem(storageKey, JSON.stringify(entries.filter(r=>pending(r)||++done<=150)));
    }
    return entries;
  }
  return {tags,slots,job,amp,title,labels,int,parse,canOperate,request,craftText,itemGrant,loadout,classify,verifyTarget,journal,pending,storageKey};
})();
if(typeof module!=='undefined') module.exports=GM110;
