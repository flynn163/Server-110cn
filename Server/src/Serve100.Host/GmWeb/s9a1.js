'use strict';
// Browser and node tests share these mutation and recovery rules.
const GmBatch = (() => {
  const storageKey = 's9a1-gm-mail-v1';
  const kindOf = record => record.kind || 'mail';
  const pending = record => !['confirmed','rejected'].includes(record.status);
  const sourceFor = (state, kind) => kind === 'credit' ? state?.creditSourceIdentity : state?.sourceIdentity;
  const belongs = (record, state) => !!sourceFor(state,kindOf(record)) && record.request.sourceIdentity === sourceFor(state,kindOf(record));
  const slotNames = ['first','second','third','fourth'];
  const mountingLabels = ['辟邪玉词条','红色词条','蓝色词条','绿色词条'];
  function freezeCopy(value) {
    if (!value || typeof value !== 'object') return value;
    return Object.freeze(Array.isArray(value) ? value.map(freezeCopy) : Object.fromEntries(Object.entries(value).map(([key,item]) => [key,freezeCopy(item)])));
  }
  function weiyangTemplate(catalog, templateId, sourceIdentity) {
    if (catalog?.ready !== true || !Array.isArray(catalog.templates) ||
      catalog.sourceIdentity && sourceIdentity && catalog.sourceIdentity !== sourceIdentity) return null;
    const matches = catalog.templates.filter(row => row?.templateId === templateId);
    if (matches.length !== 1) return null;
    const template = matches[0];
    if (!Number.isSafeInteger(templateId) || templateId < 1 || !template.name || ![0,1].includes(template.subType) ||
      !Number.isSafeInteger(template.rarity) || !Array.isArray(template.slots) || template.slots.length < 1 || template.slots.length > 4) return null;
    for (const slot of template.slots) {
      if (!slot || !(template.subType === 0 ? slot.mountingId === 0 : [1,2,3].includes(slot.mountingId)) || !Array.isArray(slot.options) || !slot.options.length) return null;
      const types = new Set();
      for (const option of slot.options) {
        if (!option || !Number.isSafeInteger(option.typeId) || option.typeId < 1 || types.has(option.typeId) || !(option.label || option.key) ||
          !Number.isSafeInteger(option.minimum) || !Number.isSafeInteger(option.maximum) || option.minimum > option.maximum || option.minimum === 0 && option.maximum === 0) return null;
        types.add(option.typeId);
      }
    }
    return template;
  }
  function validateWeiyang(catalog, templateId, spec, sourceIdentity) {
    const template = weiyangTemplate(catalog,templateId,sourceIdentity);
    if (!template) throw Error('定制索引或模板不可用，请更新索引并核对数据源后重试。');
    if (!spec?.state || !slotNames.every(key => Object.hasOwn(spec.state,key))) throw Error('定制词条必须包含完整四槽状态。');
    const state = {};
    slotNames.forEach((key,index) => {
      const value = spec.state[key], slot = template.slots[index];
      if (!slot) {
        if (value !== null) throw Error('模板未开放的词条槽必须为空。');
        state[key] = null; return;
      }
      const option = slot.options.find(option => option.typeId === value?.typeId);
      if (!option || value.mountingId !== slot.mountingId) throw Error(`第 ${index + 1} 槽词条类型或颜色无效。`);
      if (!Number.isSafeInteger(value.value) || value.value === 0 || value.value < option.minimum || value.value > option.maximum) throw Error(`第 ${index + 1} 槽数值须为 ${option.minimum}–${option.maximum} 的整数，且不能为 0。`);
      state[key] = {typeId:value.typeId,value:value.value,mountingId:value.mountingId};
    });
    return freezeCopy({state});
  }
  function weiyangSummary(catalog, templateId, spec) {
    const template = weiyangTemplate(catalog,templateId);
    if (!template) return '定制词条索引不可用';
    return template.slots.map((slot,index) => {
      const value = spec.state[slotNames[index]], option = slot.options.find(option => option.typeId === value?.typeId);
      return `第 ${index + 1} 槽 · ${slot.label || mountingLabels[slot.mountingId]} · ${option?.label || option?.key || '词条无效'} = ${value?.value}`;
    }).join('\n');
  }
  function randomUuid(provider = crypto) {
    if (provider.randomUUID) return provider.randomUUID();
    // getRandomValues also works on HTTP origins where randomUUID is absent.
    const bytes = provider.getRandomValues(new Uint8Array(16));
    bytes[6] = (bytes[6] & 15) | 64; bytes[8] = (bytes[8] & 63) | 128;
    const hex = [...bytes].map(value => value.toString(16).padStart(2,'0')).join('');
    return `${hex.slice(0,8)}-${hex.slice(8,12)}-${hex.slice(12,16)}-${hex.slice(16,20)}-${hex.slice(20)}`;
  }
  function read(storage) {
    const value = JSON.parse(storage.getItem(storageKey) || '[]');
    if (!Array.isArray(value) || value.some(row => !row?.request?.requestId)) throw Error('发放记录格式异常，请保留浏览器数据后检查。');
    for (const row of value) row.request = freezeCopy(row.request);
    return value;
  }
  function persist(storage, batch) {
    const rows = read(storage), replacements = new Map(batch.map(row => [row.request.requestId, row]));
    const next = rows.map(row => replacements.get(row.request.requestId) || row);
    const ids = new Set(rows.map(row => row.request.requestId));
    for (const row of batch) if (!ids.has(row.request.requestId)) next.push(row);
    const trimmed = next.length > 300 ? next.slice(next.length - 300) : next;
    storage.setItem(storageKey, JSON.stringify(trimmed));
  }
  function removeRecords(storage, predicate) {
    const rows = read(storage).filter(row => !predicate(row));
    storage.setItem(storageKey, JSON.stringify(rows));
    return rows.length;
  }
  function targets(characters, kind) {
    if (!characters.length || characters.length > 10000) throw Error('请先选择至少 1 个角色。');
    const seenCharacters = new Set(), seenAccounts = new Set(), selected = [];
    for (const row of characters) {
      if (!Number.isSafeInteger(row.characterId) || row.characterId < 1 || row.characterId > 65535) throw Error('角色编号无效。');
      if (seenCharacters.has(row.characterId)) continue;
      seenCharacters.add(row.characterId);
      if (kind === 'credit') {
        if (row.account === undefined || row.account === null || String(row.account).trim() === '') throw Error('角色缺少真实账号信息，无法安全充值。');
        const account = String(row.account);
        if (seenAccounts.has(account)) continue;
        seenAccounts.add(account);
      }
      selected.push(row);
    }
    return selected;
  }
  function extractMailExtras(options) {
    const extras = {};
    const notes = [];
    if (typeof options.sender === 'string' && options.sender.trim()) {
      extras.sender = options.sender.trim();
      notes.push(`发件人：${extras.sender}`);
    }
    if (typeof options.title === 'string' && options.title.trim()) {
      extras.title = options.title.trim();
      notes.push(`标题：${extras.title}`);
    }
    if (typeof options.body === 'string' && options.body.trim()) {
      extras.body = options.body.trim();
    }
    if (options.gold !== undefined && options.gold !== null && options.gold !== 0) {
      if (!Number.isSafeInteger(options.gold) || options.gold < 1 || options.gold > 999999999)
        throw Error('随信金币须为 1–999,999,999 的整数。');
      extras.gold = options.gold;
      notes.push(`金币：${options.gold.toLocaleString()}`);
    }
    if (options.qualityPercent !== undefined && options.qualityPercent !== null && options.qualityPercent !== 0) {
      if (!Number.isSafeInteger(options.qualityPercent) || options.qualityPercent < 1 || options.qualityPercent > 100)
        throw Error('装备品级须为 1–100 的整数。');
      extras.qualityPercent = options.qualityPercent;
      notes.push(options.qualityPercent === 100 ? '品级：最上级(100%)' : `品级：${options.qualityPercent}%`);
    }
    if (options.reinforcement !== undefined && options.reinforcement !== null && options.reinforcement !== 0) {
      if (!Number.isSafeInteger(options.reinforcement) || options.reinforcement < 1 || options.reinforcement > 31)
        throw Error('强化等级须为 0–31 的整数。');
      extras.reinforcement = options.reinforcement;
      notes.push(`强化 +${options.reinforcement}`);
    }
    if (options.forge !== undefined && options.forge !== null && options.forge !== 0) {
      if (!Number.isSafeInteger(options.forge) || options.forge < 1 || options.forge > 8)
        throw Error('锻造等级须为 0–8 的整数。');
      extras.forge = options.forge;
      notes.push(`锻造 +${options.forge}`);
    }
    if (options.amplificationType !== undefined && options.amplificationType !== null && options.amplificationType !== 0) {
      if (!Number.isSafeInteger(options.amplificationType) || options.amplificationType < 1 || options.amplificationType > 4)
        throw Error('红字增幅类型须为 1(体力)/2(精神)/3(力量)/4(智力)。');
      if (!Number.isSafeInteger(options.amplificationValue) || options.amplificationValue < 1 || options.amplificationValue > 65535)
        throw Error('设置红字增幅类型时，增幅数值须为 1–65535 的整数。');
      extras.amplificationType = options.amplificationType;
      extras.amplificationValue = options.amplificationValue;
      const ampNames = ['', '体力', '精神', '力量', '智力'];
      notes.push(`红字${ampNames[options.amplificationType]} +${options.amplificationValue}`);
    }
    if (options.customEpic !== undefined && options.customEpic !== null) {
      const e = options.customEpic;
      const opts = [e.option0, e.option1, e.option2, e.option3].map(v => Number(v || 0));
      const growthOnly = opts.every(v => v === 0);
      if (!growthOnly) {
        if (opts.some(v => !Number.isSafeInteger(v) || v < 1 || v > 65535))
          throw Error('自定义史诗需要 4 个有效的词条 ID（1–65535）。');
        if (new Set(opts).size !== 4) throw Error('自定义史诗的 4 个词条不能重复。');
      }
      if (!Number.isSafeInteger(e.growthLevel) || e.growthLevel < 1 || e.growthLevel > 80)
        throw Error('成长史诗成长等级须为 1–80（110 仙界史诗为 1–40）。');
      extras.customEpic = { option0: opts[0], option1: opts[1], option2: opts[2], option3: opts[3], growthLevel: e.growthLevel };
      notes.push(growthOnly ? `成长史诗 Lv.${e.growthLevel}` : `自定义史诗 成长Lv.${e.growthLevel} · 词条 ${opts.join('/')}`);
    }
    return { extras, summary: notes.join(' · ') };
  }
  function createBatch(options) {
    const {kind, sourceIdentity, uuid = randomUuid, existing = []} = options;
    if (!['mail','credit'].includes(kind) || !sourceIdentity) throw Error('发放类型或数据源无效。');
    const selected = targets(options.characters, kind);
    if (kind === 'credit' && (!Number.isSafeInteger(options.amount) || options.amount < 1 || options.amount > 2147483647)) throw Error('请输入 1–2147483647 的整数点券。');
    const goldOnly = kind === 'mail' && (options.goldOnly === true || (options.templateId === 0 && options.count === 0 && Number.isSafeInteger(options.gold) && options.gold > 0));
    if (kind === 'mail') {
      if (goldOnly) {
        if (!Number.isSafeInteger(options.gold) || options.gold < 1 || options.gold > 999999999)
          throw Error('纯金币邮件金额须为 1–999,999,999 的整数。');
      } else if (!Number.isSafeInteger(options.templateId) || options.templateId < 1 || !Number.isSafeInteger(options.count) || options.count < 1 || options.count > 1000000) {
        throw Error('请输入有效物品及数量。');
      }
    }
    const mailExtras = kind === 'mail' ? extractMailExtras(options) : { extras: {}, summary: '' };
    let weiyang;
    if (options.weiyang !== undefined && options.weiyang !== null) {
      if (kind !== 'mail') throw Error('定制玉只能通过邮件发放。');
      if (goldOnly) throw Error('纯金币邮件不支持附加定制玉。');
      if (options.customEpic) throw Error('成长史诗不能与未央定制同时设置。');
      if (options.count > 100) throw Error('定制玉每角色数量必须为 1–100 件。');
      weiyang = validateWeiyang(options.weiyangCatalog,options.templateId,options.weiyang,sourceIdentity);
    }
    if (options.customEpic) {
      if (kind !== 'mail') throw Error('自定义史诗只能通过邮件发放。');
      if (goldOnly) throw Error('纯金币邮件不支持自定义史诗。');
    }
    const effectiveTemplateId = goldOnly ? 0 : options.templateId;
    const effectiveCount = goldOnly ? 0 : options.count;
    const repeat = kind === 'mail' && Number.isSafeInteger(options.repeat) && options.repeat > 1 ? Math.min(20, options.repeat) : 1;
    const batchId = uuid(), created = new Date().toISOString();
    const out = [];
    for (const row of selected) {
      for (let copy = 0; copy < repeat; copy++) {
        let requestId = uuid();
        if (kind === 'credit') requestId = '3157' + row.characterId.toString(16).padStart(4,'0') + requestId.slice(8);
        const request = {characterId:row.characterId, requestId, sourceIdentity};
        if (kind === 'credit') request.amount = options.amount;
        else {
          request.templateId = effectiveTemplateId;
          request.count = effectiveCount;
          Object.assign(request, mailExtras.extras);
        }
        if (weiyang) request.weiyang = freezeCopy(weiyang);
        const record = {kind, batchId, account:row.account, request:Object.freeze(request), target:`${row.name} · #${row.characterId} · ${row.account ?? '账号未知'}`,
          name:kind === 'credit' ? '点券' : (goldOnly ? `纯金币邮件 (${options.gold.toLocaleString()})` : options.name), created, status:'prepared'};
        if (weiyang) record.configuration = weiyangSummary(options.weiyangCatalog,options.templateId,weiyang);
        else if (mailExtras.summary) record.configuration = mailExtras.summary;
        out.push(record);
      }
    }
    return out;
  }
  function summarize(batch, completed = 0) {
    const summary = {total:batch.length, completed, confirmed:0, queued:0, unknown:0, rejected:0, prepared:0};
    for (const row of batch) {
      const status = ['confirmed','queued','rejected'].includes(row.status) ? row.status : ['submitted','unknown'].includes(row.status) ? 'unknown' : 'prepared';
      summary[status]++;
    }
    return summary;
  }
  function parseReply(text) {
    return JSON.parse(text,(key,value,context) => {
      // Mail IDs are opaque Int64 values. Preserve their original digits before JSON rounds them.
      if (key === 'messageId' && typeof value === 'number' && !Number.isSafeInteger(value))
        return context?.source ?? null;
      return value;
    });
  }
  function validMailId(value) {
    if (typeof value === 'number') return Number.isSafeInteger(value) && value > 0;
    return typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n;
  }
  async function sendBatch(batch, {storage, send, sendMailBatch, sendCreditBatch, onProgress = () => {}}) {
    if (!batch.length) throw Error('没有可发送的请求。');
    for (const record of batch) record.request = freezeCopy(record.request);
    persist(storage, batch);
    let completed = 0;
    onProgress(summarize(batch, completed));
    const applyResult = (record, previous, result) => {
      const isCredit = kindOf(record) === 'credit';
      if (!result || !result.success || !result.readBack) {
        const rejected = ['Rejected','Forbidden','LeaseLost','PersistenceFailure'].includes(result?.status);
        record.status = ['confirmed','queued'].includes(previous) ? previous
          : rejected && !['unknown','submitted'].includes(previous) ? 'rejected' : 'unknown';
        record.error = result?.error || '服务端未确认保存结果。';
        return;
      }
      if (result.queued === true && result.status === 'Queued') record.status = 'queued';
      else if (!result.queued && ['Granted','Replay'].includes(result.status) &&
        (isCredit ? Number.isSafeInteger(result.currentCera) : validMailId(result.messageId))) record.status = 'confirmed';
      else {
        record.status = ['confirmed','queued'].includes(previous) ? previous : 'unknown';
        record.error = '服务端回执不完整，需核对原请求。';
        return;
      }
      record.result = result; delete record.error;
    };
    const batchSender = sendMailBatch && batch.every(row => kindOf(row) === 'mail') ? sendMailBatch
      : sendCreditBatch && batch.every(row => kindOf(row) === 'credit') ? sendCreditBatch : null;
    if (batchSender) {
      const chunkSize = 25;
      for (let offset = 0; offset < batch.length; offset += chunkSize) {
        const chunk = batch.slice(offset, offset + chunkSize);
        const previousStates = chunk.map(record => {
          const prev = record.status;
          record.status = ['confirmed','queued'].includes(prev) ? prev : 'submitted';
          return prev;
        });
        persist(storage, chunk);
        try {
          const response = await batchSender(chunk.map(record => record.request));
          const list = Array.isArray(response?.results) ? response.results : null;
          if (!list || list.length !== chunk.length) throw Error('批量回执数量与请求不一致。');
          for (let i = 0; i < chunk.length; i++) applyResult(chunk[i], previousStates[i], list[i]);
        } catch (error) {
          for (let i = 0; i < chunk.length; i++) {
            const prev = previousStates[i];
            chunk[i].status = ['confirmed','queued'].includes(prev) ? prev
              : error.rejected && !['unknown','submitted'].includes(prev) ? 'rejected' : 'unknown';
            chunk[i].error = error.message;
          }
        }
        persist(storage, chunk);
        completed += chunk.length;
        onProgress(summarize(batch, completed));
      }
      return summarize(batch, completed);
    }
    for (const record of batch) {
      const previous = record.status;
      record.status = ['confirmed','queued'].includes(previous) ? previous : 'submitted';
      persist(storage, [record]);
      try {
        const result = await send(kindOf(record) === 'credit' ? '/api/s9a1/credit' : '/api/s9a1/grant', record.request);
        applyResult(record, previous, result);
      } catch (error) {
        record.status = ['confirmed','queued'].includes(previous) ? previous
          : error.rejected && !['unknown','submitted'].includes(previous) ? 'rejected' : 'unknown';
        record.error = error.message;
      }
      persist(storage, [record]);
      onProgress(summarize(batch, ++completed));
    }
    return summarize(batch, completed);
  }
  return {storageKey, kindOf, pending, sourceFor, belongs, randomUuid, read, removeRecords, targets, createBatch, summarize, parseReply, sendBatch, slotNames, mountingLabels, weiyangTemplate, validateWeiyang, weiyangSummary};
})();
if (typeof module !== 'undefined' && module.exports) module.exports = GmBatch;

if (typeof document !== 'undefined') {
const $ = id => document.getElementById(id);
const FAV_KEY = 's9a1-gm-fav-v1';
const rarities = ['普通','高级','稀有','神器','史诗','勇者','传说','神话'];
const jobNames = {
  0:'鬼剑士(男)', 1:'格斗家(女)', 2:'神枪手(男)', 3:'魔法师(女)', 4:'光职者(男)',
  5:'神枪手(女)', 6:'暗夜使者', 7:'格斗家(男)', 8:'魔法师(男)', 9:'黑暗武士',
  10:'缔造者', 11:'鬼剑士(女)', 12:'守护者', 13:'魔枪士', 14:'光职者(女)', 15:'枪剑士',
  16:'弓箭手'
};
const awakenStageNames = ['未觉醒', '一次觉醒', '二次觉醒', '三次觉醒'];
const tagLabels = {
  weapon:'武器', coat:'上衣', shoulder:'头肩', pants:'下装', shoes:'鞋', waist:'腰带',
  amulet:'项链', wrist:'手镯', ring:'戒指', support:'辅助装备', 'magic stone':'魔法石',
  earring:'耳环', 'title name':'称号', creature:'宠物', 'artifact red':'宠物装备(红)',
  'artifact blue':'宠物装备(蓝)', 'artifact green':'宠物装备(绿)',
  'hat avatar':'帽子时装', 'hair avatar':'头发时装', 'face avatar':'脸部时装',
  'breast avatar':'胸部时装', 'coat avatar':'上衣时装', 'pants avatar':'下装时装',
  'waist avatar':'腰部时装', 'shoes avatar':'鞋时装', 'skin avatar':'皮肤时装',
  'aurora avatar':'光环时装', 'weapon avatar':'武器装扮',
  skin:'皮肤', aurora:'光环', hair:'头发', hat:'帽子', face:'脸部', neck:'胸部',
  waste:'消耗品', 'enchant waste':'附魔宝珠/消耗', material:'材料', recipe:'设计图',
  quest:'任务品', 'material expert job':'副职业材料', booster:'礼盒/礼包',
  'booster selection':'自选礼盒', 'usable cera package':'点券礼包', etc:'杂物/功能券',
  throw:'投掷品', stackable:'堆叠品', equipment:'装备', odd:'未央玉/辟邪玉',
  card:'附魔卡片', 'upgrade card':'附魔卡', 'upgrade bead':'附魔宝珠',
  emblem:'徽章', 'avatar emblem':'时装徽章', flag:'勋章',
  'flag gem':'守护珠', insignia:'勋章', gem:'守护珠', talisman:'护石', rune:'符文',
  contract:'契约', feed:'宠物饲料', legacy:'传承',
  charm:'符咒', 'name tag':'名称装饰', 'support weapon':'辅助武器',
  'upgradable legacy':'升级传承', 'town and dungeon':'城镇/地下城消耗品', 'expert town potion':'专业城镇药剂',
  'cera package':'点券商城礼包', compass:'罗盘', disguise:'变身道具', 'auto enchant':'自动附魔', dye:'染色剂',
  'unlimited waste':'无限消耗品', 'dungeon and life recipe':'地下城/生活设计图', 'getitem use action':'使用获得道具',
  coupon:'兑换券', 'couple room item':'婚房道具', 'dungeon and life booster':'地下城/生活礼盒', 'cera booster':'点券礼盒',
  'random disguise':'随机变身道具', 'guild contents':'公会内容', virtual:'虚拟道具', 'achievement item':'成就道具',
  'avatar gift':'时装礼盒', 'random upgradable legacy':'随机升级传承', 'upgrade limit cube':'升级限制魔方',
  'random reward item':'随机奖励道具', 'quest receive':'任务领取', 'monster tarot card':'怪物塔罗牌', set:'套装',
  'auto use special buff':'自动特殊增益', 'unlimited town and dungeon':'无限城镇/地下城消耗品', 'booster random':'随机礼盒',
  'waste instant item':'消耗品(即用)', 'gold kaleido':'黄金变换券', 'item upgrad buff amplify upgrade':'增幅升级券',
  'item upgrad buff usual upgrade':'强化升级券', 'grouped random box':'组合随机礼盒', 'multi upgradable legacy':'多重升级传承',
  'smart drop':'智能掉落', 'teleport potion':'传送药水', 'only effect':'仅效果', 'global effect':'全局效果',
  'remodel lottery':'改造抽奖', 'stackable legacy':'堆叠传承', 'equipment effect':'装备效果', 'lucky box':'幸运礼盒',
  'new lucky box':'新幸运礼盒', 'scale effect':'天平效果', 'town status potion':'城镇状态药水', 'apc legacy':'APC传承',
  'material instant item':'材料(即用)', 'new lucky box gold':'新幸运礼盒(金)', 'random goblin upgradable legacy':'随机哥布林升级传承',
  'random ss upgradable legacy':'随机SS升级传承', consumption:'消耗品', 'creature expitem':'宠物经验道具',
  'motion usable':'动作道具', 'multi upgradable legacy bonus cera':'多重升级传承(点券)', 'npc teleport potion':'NPC传送药水',
  'unlimited etc':'无限杂物/功能'
};
const subLabels = {
  ssword:'短剑', katana:'太刀', club:'钝器', hsword:'巨剑', lswd:'巨剑', msword:'巨剑',
  beamsword:'光剑', beamswd:'光剑', knuckle:'手套', gauntlet:'臂铠', claw:'爪',
  boxglove:'拳套', tonfa:'东方棍', revolver:'左轮枪', bowgun:'手弩', automatic:'自动手枪',
  musket:'步枪', hcannon:'手炮', spear:'矛', pole:'棍棒', rod:'魔杖', staff:'法杖',
  broom:'扫把', cross:'十字架', rosary:'念珠', totem:'图腾', scythe:'镰刀', axe:'战斧',
  dagger:'匕首', twinsword:'双剑', twinswd:'双剑', wand:'权杖', chakraweapon:'苦无',
  pike:'长枪', longlance:'长枪', halberd:'战戟', beamspear:'光枪', beam_spear:'光枪',
  javelin:'暗矛', javalin:'暗矛', lblade:'长刀', odachi:'长刀', sblade:'小太刀',
  kodachi:'小太刀', mswd:'重剑', square_sword:'重剑', coreswd:'源力剑', core_blade:'源力剑',
  shield:'盾牌', longbow:'长弓', lyra_bow:'仙弦弓', ether_bow:'以太弓', arbalest:'玄机弓',
  lbow:'长弓', sbow:'短弓'
};
const wornSlots = {
  12:'武器', 13:'称号', 14:'上衣', 15:'头肩', 16:'下装', 17:'鞋', 18:'腰带',
  19:'项链', 20:'手镯', 21:'戒指', 22:'辅助装备', 23:'魔法石', 24:'副手武器',
  25:'耳环', 30:'名称装饰', 31:'护符', 32:'勋章', 34:'护石(1)', 35:'护石(2)',
  36:'护石(3)', 37:'辟邪玉'
};
const ampLabels = { 1:'体力', 2:'精神', 3:'力量', 4:'智力' };
const directoryMessages = {
  NotActivated: '角色库尚未激活',
  IdentityMismatch: '角色库身份不匹配',
  LocalEntryDisabled: '角色模块未启用',
  Unavailable: '角色目录当前不可用'
};

let state = null, kind = '', page = 0, total = 0, busy = false, searchEpoch = 0, poll = null;
let filterTag = '', filterSub = '';
let categoryTree = [], categoryExpanded = new Set(), categoryTreeInitialized = false;
const TREE_EXPAND_KEY = 's9a1-gm-tree-expanded-v1';
const TREE_FAV_KEY = 's9a1-gm-tree-fav-v1';
const RECENT_SEARCH_KEY = 's9a1-gm-recent-search-v1';
let treeFavorites = [], recentSearches = [];
function readJsonStorage(key, fallback) {
  try { const raw = localStorage.getItem(key); return raw ? JSON.parse(raw) : fallback; } catch { return fallback; }
}
function writeJsonStorage(key, value) {
  try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* ignore quota/private mode */ }
}
treeFavorites = readJsonStorage(TREE_FAV_KEY, []);
if (!Array.isArray(treeFavorites)) treeFavorites = [];
recentSearches = readJsonStorage(RECENT_SEARCH_KEY, []);
if (!Array.isArray(recentSearches)) recentSearches = [];
const storedTreeExpanded = readJsonStorage(TREE_EXPAND_KEY, []);
if (Array.isArray(storedTreeExpanded)) for (const key of storedTreeExpanded) if (typeof key === 'string') categoryExpanded.add(key);
let directory = [], selectedIds = new Set(), selectionIdentity = null, focusedCharId = 0;
let onlinePlayers = [], onlineMap = new Map();
let weiyangCatalog = null, weiyangSignature = '', categoriesLoaded = false;
let jobCatalog = null;
let batchCart = [], questChapters = [], questChaptersLoaded = false;
let currentInspect = null, selectedMailIds = new Set();
let auditPage = 0, auditTotal = 0;
let activePane = 'pane-items';

const jobText = j => jobNames[j] ?? `职业 ${j}`;
const tagText = t => tagLabels[t] || t || '—';
const subText = s => s ? (subLabels[s] || s) : '';
const fmtTime = sec => {
  if (!sec || sec <= 0) return '—';
  const d = new Date(sec * 1000);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleString('zh-CN', { hour12: false });
};
const fmtContract = expiresAt => {
  const now = Math.floor(Date.now() / 1000);
  if (!expiresAt || expiresAt <= now) return { active: false, text: '未开通 / 已过期' };
  const days = Math.ceil((expiresAt - now) / 86400);
  return { active: true, text: `${fmtTime(expiresAt)}（剩 ${days} 天）` };
};
const canSelectCharacters = () => state?.directoryStatus === 'Ready' && !busy;
const canDeliver = () => !!(state?.serverRunning && state.directoryStatus === 'Ready' && !busy);
const selectedCharacters = () => directory.filter(row => selectedIds.has(row.characterId));
const focusedCharacter = () => directory.find(row => row.characterId === focusedCharId) || (selectedIds.size === 1 ? directory.find(row => selectedIds.has(row.characterId)) : null);
const customTemplate = (id = Number($('weiyang-template')?.value)) => GmBatch.weiyangTemplate(weiyangCatalog, id, state?.sourceIdentity);
const customTemplates = () => (Array.isArray(weiyangCatalog?.templates) ? weiyangCatalog.templates : []).filter(row => customTemplate(row?.templateId));
const records = () => GmBatch.read(localStorage);

function show(message, error = false) {
  const box = $('feedback');
  if (!box) return;
  box.hidden = false;
  box.textContent = message;
  box.classList.toggle('error', error);
}

async function api(path, body) {
  const response = await fetch(path, {
    cache: 'no-store',
    credentials: 'same-origin',
    method: body ? 'POST' : 'GET',
    headers: body ? { 'Content-Type': 'application/json', 'X-GM-Token': state?.token || '' } : {},
    body: body ? JSON.stringify(body) : undefined
  });
  const text = await response.text();
  const value = text ? GmBatch.parseReply(text) : {};
  if (!response.ok || value.success === false) {
    const error = Error(value.error || `请求失败 (${response.status})`);
    error.rejected = ['Rejected','Forbidden','LeaseLost','PersistenceFailure'].includes(value.status);
    throw error;
  }
  return value;
}

// ===== 页签切换 =====
function switchPane(paneId, updateHash = true) {
  if (!$(paneId)) paneId = 'pane-items';
  activePane = paneId;
  document.querySelectorAll('.s9-tab').forEach(btn => {
    if (!btn.dataset?.pane) return;
    const on = btn.dataset.pane === paneId;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-selected', String(on));
  });
  ['pane-items','pane-inspect','pane-wallet','pane-weiyang','pane-epic','pane-online','pane-audit'].forEach(id => {
    const p = $(id);
    if (!p) return;
    const on = id === paneId;
    p.hidden = !on;
    p.classList.toggle('active', on);
  });
  if (updateHash && typeof location !== 'undefined' && typeof history !== 'undefined' && location.hash !== '#' + paneId) {
    history.replaceState(null, '', '#' + paneId);
  }
  if (paneId === 'pane-inspect' && focusedCharacter()) loadInspect(focusedCharacter().characterId);
  if (paneId === 'pane-wallet') {
    if (!jobCatalog) loadJobCatalog().catch(() => {});
    if (focusedCharacter()) loadInspect(focusedCharacter().characterId);
  }
  if (paneId === 'pane-online') loadOnline().catch(e => show(e.message, true));
  if (paneId === 'pane-audit') { renderRecords(); loadAudit(0).catch(e => show(e.message, true)); }
}

function switchSubPane(subId) {
  document.querySelectorAll('.s9-subtab').forEach(b => {
    if (b.dataset?.sub) b.classList.toggle('active', b.dataset.sub === subId);
  });
  ['sub-worn','sub-bag','sub-cargo','sub-mails'].forEach(id => {
    const p = $(id);
    if (!p) return;
    p.hidden = id !== subId;
    p.classList.toggle('active', id === subId);
  });
}

// ===== 收藏夹 =====
function loadFavs() {
  try {
    const arr = JSON.parse(localStorage.getItem(FAV_KEY) || '[]');
    return Array.isArray(arr) ? arr.filter(x => x && x.itemId > 0) : [];
  } catch { return []; }
}
function saveFavs(list) { localStorage.setItem(FAV_KEY, JSON.stringify(list.slice(0, 40))); renderFavs(); }
function isFav(itemId) { return loadFavs().some(x => x.itemId === itemId); }
function toggleFav(item) {
  const list = loadFavs();
  const idx = list.findIndex(x => x.itemId === item.itemId);
  if (idx >= 0) list.splice(idx, 1);
  else list.unshift({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag, rarity: item.rarity, stackLimit: item.stackLimit || 0 });
  saveFavs(list);
}
function renderFavs() {
  const list = loadFavs();
  const bar = $('fav-bar'), box = $('fav-list');
  if (!bar || !box) return;
  bar.hidden = !list.length;
  box.replaceChildren();
  for (const item of list) {
    const chip = document.createElement('span');
    chip.className = 's9-fav-chip';
    const label = document.createElement('span');
    label.textContent = `${item.name} (#${item.itemId})`;
    const sendBtn = document.createElement('button');
    sendBtn.type = 'button';
    sendBtn.textContent = '发邮件';
    sendBtn.disabled = !canDeliver() || !selectedIds.size;
    sendBtn.onclick = () => {
      if (item.kind === 'equipment') { createGrant(item, 1); return; }
      const raw = typeof prompt === 'function' ? prompt(`发送「${item.name}」(#${item.itemId}) 数量（1–1000000）：`, '1') : '1';
      if (raw === null) return;
      createGrant(item, Number(raw.trim()));
    };
    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.textContent = '+清单';
    addBtn.disabled = busy;
    addBtn.onclick = () => addToCart(item, 1);
    const rmBtn = document.createElement('button');
    rmBtn.type = 'button';
    rmBtn.textContent = '×';
    rmBtn.title = '移除收藏';
    rmBtn.onclick = () => {
      toggleFav(item);
      $('items')?.querySelectorAll('span').forEach(b => {
        if (b.dataset?.favId === String(item.itemId)) { b.classList.toggle('on', false); b.textContent = '☆'; }
      });
    };
    chip.append(label, sendBtn, addBtn, rmBtn);
    box.append(chip);
  }
}

// ===== 免弹窗快发偏好 & 表格多选 & 快速批量粘贴 =====
const FAST_KEY = 's9a1-gm-fast-v1';
const selectedTableItems = new Map();
function isFastMode() {
  const cb = $('fast-no-confirm');
  return cb ? cb.checked : true;
}
function fastConfirm(message) {
  return isFastMode() ? true : confirm(message);
}
function initFastToggle() {
  const cb = $('fast-no-confirm');
  if (!cb) return;
  try {
    const saved = localStorage.getItem(FAST_KEY);
    if (saved === '0') cb.checked = false;
    else cb.checked = true;
  } catch { cb.checked = true; }
  cb.onchange = () => {
    try { localStorage.setItem(FAST_KEY, cb.checked ? '1' : '0'); } catch {}
  };
}
function updateTableBatchBar() {
  const bar = $('table-batch-bar');
  if (!bar) return;
  const n = selectedTableItems.size;
  bar.hidden = n === 0;
  if ($('table-sel-count')) $('table-sel-count').textContent = `已勾选 ${n} 项物品`;
  if ($('table-send-selected')) $('table-send-selected').disabled = !canDeliver() || !selectedIds.size || n === 0;
  if ($('table-cart-selected')) $('table-cart-selected').disabled = busy || n === 0;
  const allCb = $('items-check-all');
  if (allCb) {
    const rowCbs = [...($('items')?.querySelectorAll('input[data-row-check]') || [])].filter(c => !c.disabled);
    allCb.checked = rowCbs.length > 0 && rowCbs.every(c => c.checked);
  }
}

function parsePasteLines(rawText) {
  const lines = String(rawText || '').split(/\r?\n/);
  const merged = new Map();
  const badLines = [];
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].replace(/#.*$/, '').replace(/\/\/.*$/, '').trim();
    if (!line) continue;
    const m = line.match(/^(\d+)(?:[\s,，:：×xX*]+(\d+))?$/);
    if (!m) { badLines.push(`第 ${i + 1} 行无法识别：${line}`); continue; }
    const id = Number(m[1]);
    const qty = m[2] ? Number(m[2]) : 1;
    if (!Number.isSafeInteger(id) || id < 1 || !Number.isSafeInteger(qty) || qty < 1 || qty > 1000000) {
      badLines.push(`第 ${i + 1} 行数值超限：${line}`); continue;
    }
    merged.set(id, Math.min(1000000, (merged.get(id) || 0) + qty));
  }
  return { entries: [...merged.entries()].map(([itemId, count]) => ({ itemId, count })), badLines };
}

async function resolveAndRunPaste(sendImmediately) {
  const raw = $('paste-items-input')?.value || '';
  const statusEl = $('paste-status');
  const { entries, badLines } = parsePasteLines(raw);
  if (badLines.length) {
    const msg = badLines.slice(0, 4).join('；') + (badLines.length > 4 ? ` 等 ${badLines.length} 处错误` : '');
    if (statusEl) statusEl.textContent = msg;
    show(msg, true);
    return;
  }
  if (!entries.length) { show('请先在文本框中粘贴至少一行「物品ID 数量」。', true); return; }
  if (entries.length > 200) { show('单次批量粘贴最多支持 200 种物品。', true); return; }
  try {
    if (statusEl) statusEl.textContent = `正在解析 ${entries.length} 种物品…`;
    const res = await api('/api/s9a1/items/resolve', { ids: entries.map(e => e.itemId) });
    const byId = new Map((res.items || []).map(it => [it.itemId, it]));
    const missing = res.missing || [];
    const unsupported = [];
    const resolved = [];
    for (const entry of entries) {
      const item = byId.get(entry.itemId);
      if (!item) continue;
      if (item.kind === 'odd' || item.tag === 'odd' || item.mailUnsupportedReason) {
        unsupported.push(`${item.name}(#${item.itemId})`);
        continue;
      }
      const maxQty = item.kind === 'equipment' ? 20 : 1000000;
      const count = Math.min(maxQty, entry.count);
      resolved.push({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count });
    }
    const notes = [];
    if (missing.length) notes.push(`未找到 ID：${missing.slice(0, 8).join(', ')}${missing.length > 8 ? '…' : ''}`);
    if (unsupported.length) notes.push(`需走定制入口：${unsupported.slice(0, 5).join('、')}`);
    if (!resolved.length) {
      const msg = notes.join('；') || '没有可发送的有效物品。';
      if (statusEl) statusEl.textContent = msg;
      show(msg, true);
      return;
    }
    if (statusEl) statusEl.textContent = `已解析 ${resolved.length} 种物品` + (notes.length ? `（${notes.join('；')}）` : '');
    if (!sendImmediately) {
      for (const r of resolved) addToCart(r, r.count, true);
      renderCart();
      show(`已将 ${resolved.length} 种物品加入待发清单` + (notes.length ? `；${notes.join('；')}` : ''));
      return;
    }
    await sendItemsBatch(resolved, '快速粘贴批量发物');
  } catch (error) {
    if (statusEl) statusEl.textContent = error.message;
    show(error.message, true);
  }
}

async function sendItemsBatch(entries, titleLabel = '批量发物') {
  if (!canDeliver() || !entries.length) return false;
  const targets = selectedCharacters();
  if (!targets.length) throw Error('请先在左侧勾选至少 1 个角色。');
  const batchId = GmBatch.randomUuid(), all = [];
  for (const entry of entries) {
    const isEquip = entry.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    if (!Number.isSafeInteger(entry.count) || entry.count < 1 || entry.count > maxQty)
      throw Error(`「${entry.name}」数量无效（${isEquip ? '装备 1–20 件' : '1–1,000,000'}）。`);
    let autoEpic = null;
    if (isEquip) {
      const info = await epicOptionsOf(entry.itemId);
      if ((info?.customEpic || info?.growthCapable) && (!craftEpic || Number(craftEpic.templateId) !== Number(entry.itemId))) {
        autoEpic = savedEpicExtras(entry, info);
        if (!autoEpic) {
          openCraftEpicForItem(entry, info);
          throw Error(info.customEpic
            ? `「${entry.name}」是自定义史诗：已自动打开顶部“高级设置 → 自定义史诗参数”并加载模板 ${entry.itemId}，请选择 4 个词条与成长等级，再点发送。`
            : `「${entry.name}」是 105/110 可成长史诗：已自动打开顶部“高级设置 → 自定义史诗参数”并加载模板 ${entry.itemId}，请设置成长等级，再点发送。`);
        }
      }
    }
    const extras = readMailExtras(entry);
    if (autoEpic) extras.customEpic = autoEpic;
    if (extras.forge > 0 && entry.tag !== 'weapon')
      throw Error(`「${entry.name}」不是武器，不能携带锻造等级；请先将锻造归 0。`);
    const sub = GmBatch.createBatch({
      kind: 'mail',
      characters: targets,
      sourceIdentity: state.sourceIdentity,
      templateId: entry.itemId,
      count: isEquip ? 1 : entry.count,
      repeat: isEquip ? entry.count : 1,
      name: entry.name,
      ...extras
    });
    for (const row of sub) { row.batchId = batchId; all.push(row); }
  }
  const preview = entries.slice(0, 6).map(e => `${e.name} (#${e.itemId}) × ${e.count}`).join('\n')
    + (entries.length > 6 ? `\n…另 ${entries.length - 6} 种物品` : '');
  const advLine = $('mail-advanced-summary')?.textContent !== '默认普通邮件'
    ? `\n高级设置：${$('mail-advanced-summary').textContent}` : '';
  if (!fastConfirm(`【${titleLabel}】向 ${targets.length} 个角色并发发送 ${entries.length} 种物品（共 ${all.length} 封邮件）？\n${preview}${advLine}\n收件角色：${targets.slice(0, 5).map(r => r.name).join('、')}${targets.length > 5 ? ` 等 ${targets.length} 人` : ''}`)) return false;
  await runBatch(all, { useMailBatch: all.length >= 2 });
  return true;
}

// ===== 110CN 批量待发清单（购物车，支持携带高级邮件与装备打造参数）=====
function renderCart() {
  const panel = $('cart-panel'), list = $('cart-items'), pill = $('cart-pill');
  if (pill) {
    pill.textContent = `待发清单 ${batchCart.length}`;
    pill.classList.toggle('highlight', batchCart.length > 0);
  }
  if (!panel || !list) return;
  panel.hidden = batchCart.length === 0;
  if ($('cart-count')) $('cart-count').textContent = `共 ${batchCart.length} 种物品`;
  const advText = $('mail-advanced-summary')?.textContent || '默认普通邮件';
  if ($('cart-extra-hint')) {
    $('cart-extra-hint').textContent = advText === '默认普通邮件'
      ? '一键并发发送给所有已勾选角色，无需逐条等待（装备支持 1–20 件自动拆分并发）。'
      : `发送时将自动应用当前高级设置：${advText}（装备打造仅对装备类物品生效）。`;
  }
  list.replaceChildren();
  batchCart.forEach((entry, index) => {
    const isEquip = entry.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    const chip = document.createElement('span');
    chip.className = 's9-cart-chip';
    const label = document.createElement('span');
    label.textContent = `${entry.name} (#${entry.itemId})`;
    const qty = document.createElement('input');
    qty.type = 'number'; qty.min = '1'; qty.max = String(maxQty);
    qty.value = String(entry.count);
    qty.disabled = busy;
    qty.onchange = () => {
      const n = Number(qty.value);
      if (!Number.isSafeInteger(n) || n < 1 || n > maxQty) { qty.value = String(entry.count); return; }
      entry.count = n;
    };
    const remove = document.createElement('button');
    remove.type = 'button'; remove.textContent = '×'; remove.title = '移除';
    remove.onclick = () => { batchCart.splice(index, 1); renderCart(); };
    chip.append(label, qty, remove);
    list.append(chip);
  });
  updateSendButtons();
}

function addToCart(item, count, silent = false) {
  if (item.mailUnsupportedReason) { if (!silent) show(item.mailUnsupportedReason, true); return; }
  const isEquip = item.kind === 'equipment';
  const maxQty = isEquip ? 20 : 1000000;
  if (!Number.isSafeInteger(count) || count < 1 || count > maxQty) {
    if (!silent) show(isEquip ? '装备单次数量须为 1–20 件。' : '请输入 1–1,000,000 的有效数量。', true);
    return;
  }
  const existing = batchCart.find(row => row.itemId === item.itemId);
  if (existing) existing.count = Math.min(maxQty, existing.count + count);
  else batchCart.push({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count });
  if (!silent) {
    renderCart();
    show(`已加入待发清单：${item.name} × ${count}（当前共 ${batchCart.length} 种物品）`);
  }
}

async function sendCartBatch() {
  if (!canDeliver() || !batchCart.length) return;
  try {
    const sent = await sendItemsBatch(batchCart, '清单批量发放');
    if (sent) { batchCart = []; renderCart(); }
  } catch (error) { show(error.message, true); }
}

// ===== 高级邮件与打造读取 =====
let craftEpic = null;
const epicOptionsCache = new Map();
const EPIC_CFG_KEY = 's9a1-gm-craft-epics-v1';
function loadSavedEpics() {
  try {
    const value = JSON.parse(localStorage.getItem(EPIC_CFG_KEY) || '{}');
    return value && typeof value === 'object' && !Array.isArray(value) ? value : {};
  } catch { return {}; }
}
function forgetSavedEpic(templateId) {
  const map = loadSavedEpics();
  const key = String(templateId || '');
  if (!key || !(key in map)) return;
  delete map[key];
  try { localStorage.setItem(EPIC_CFG_KEY, JSON.stringify(map)); } catch {}
}
function saveCurrentCraftEpic() {
  if (!craftEpic || !craftEpicValid()) return;
  const { opts, level } = craftEpicSpec();
  const map = loadSavedEpics();
  map[String(craftEpic.templateId)] = {
    templateId: craftEpic.templateId, name: craftEpic.name,
    customEpic: !!craftEpic.customEpic, opts, level, growthMax: craftEpic.growthMax
  };
  try { localStorage.setItem(EPIC_CFG_KEY, JSON.stringify(map)); } catch {}
}
function savedEpicExtras(entry, info) {
  if (!info || !(info.customEpic || info.growthCapable)) return null;
  const saved = loadSavedEpics()[String(entry.itemId)];
  if (!saved) return null;
  let opts = Array.isArray(saved.opts) ? saved.opts.map(Number) : [];
  if (info.customEpic) {
    if (!(opts.length === 4 && opts.every(v => Number.isSafeInteger(v) && v > 0) && new Set(opts).size === 4)) return null;
  } else {
    const fixed = Array.isArray(info.fixedOptions) ? info.fixedOptions.map(Number) : null;
    opts = fixed && fixed.length === 4 ? fixed : [0, 0, 0, 0];
  }
  const level = Number(saved.level);
  const max = Number(info.growthMax || saved.growthMax || 0);
  if (!Number.isSafeInteger(level) || level < 1 || !Number.isSafeInteger(max) || level > max) return null;
  return { option0: opts[0], option1: opts[1], option2: opts[2], option3: opts[3], growthLevel: level };
}
function openCraftEpicForItem(entry, info) {
  const details = $('mail-advanced');
  if (details) details.open = true;
  if ($('craft-epic-template')) $('craft-epic-template').value = String(entry.itemId);
  if (info && (info.customEpic || info.growthCapable)) {
    craftEpic = info;
    if ($('craft-epic-level')) $('craft-epic-level').value = '1';
    renderCraftEpic();
  }
  const target = $('craft-epic-template');
  target?.scrollIntoView?.({ behavior: 'smooth', block: 'center' });
  target?.focus?.();
}
async function epicOptionsOf(templateId) {
  const id = Number(templateId);
  if (!Number.isSafeInteger(id) || id <= 0) return null;
  if (epicOptionsCache.has(id)) return epicOptionsCache.get(id);
  let result = null;
  try { result = await api(`/api/s9a1/epic-options?templateId=${id}`); } catch { result = null; }
  epicOptionsCache.set(id, result);
  return result;
}
function craftEpicSpec() {
  if (!craftEpic) return null;
  const opts = [1, 2, 3, 4].map(i => Number($(`craft-epic-opt-${i}`)?.value || 0));
  const level = Number($('craft-epic-level')?.value || 0);
  return { opts, level };
}
function craftEpicValid() {
  if (!craftEpic) return false;
  const { opts, level } = craftEpicSpec();
  const optionsOk = craftEpic.customEpic
    ? (opts.every(v => Number.isSafeInteger(v) && v > 0) && new Set(opts).size === 4)
    : true;
  return optionsOk && Number.isSafeInteger(level) && level >= 1 && level <= craftEpic.growthMax;
}
function renderCraftEpic() {
  const selects = [1, 2, 3, 4].map(i => $(`craft-epic-opt-${i}`));
  const levelInput = $('craft-epic-level');
  const hint = $('craft-epic-hint');
  if (!craftEpic) {
    for (const sel of selects) {
      if (!sel) continue;
      sel.replaceChildren(new Option('先填写模板 ID 并加载', ''));
      sel.disabled = true;
    }
    if (levelInput) { levelInput.disabled = true; levelInput.value = '1'; levelInput.max = '80'; }
    if (hint) hint.textContent = '加载后：自定义史诗选 4 个不同词条，固定词条成长史诗只需设成长等级（105 史诗 1–80 / 110 仙界 1–40）。在下方列表点该模板的「发邮件/成长等级」、批量待发清单或快速粘贴发物都会自动携带这组参数。';
    updateAdvancedSummary();
    return;
  }
  const info = craftEpic;
  if (info.customEpic) {
    for (let idx = 0; idx < 4; idx++) {
      const sel = selects[idx];
      if (!sel) continue;
      const prev = sel.value;
      sel.replaceChildren();
      const ph = new Option('请选择词条', ''); ph.disabled = true; ph.selected = true; sel.append(ph);
      for (const opt of info.options) {
        const label = info.optionLabels?.[String(opt)] || '';
        const o = new Option(label ? `词条 ${opt} · ${label}` : `词条 ${opt}`, String(opt));
        if (label) o.title = label;
        sel.append(o);
      }
      sel.disabled = false;
      if (prev && [...sel.options].some(o => o.value === prev)) sel.value = prev;
    }
  } else {
    const fixed = Array.isArray(info.fixedOptions) ? info.fixedOptions.filter(v => v > 0) : [];
    for (const sel of selects) {
      if (!sel) continue;
      sel.replaceChildren(new Option(fixed.length ? '固定词条（不可改）' : '默认词条（不可改）', ''));
      sel.disabled = true;
    }
  }
  if (levelInput) {
    levelInput.disabled = false;
    levelInput.min = '1';
    levelInput.max = String(info.growthMax);
    const cur = Number(levelInput.value || 0);
    if (!Number.isSafeInteger(cur) || cur < 1 || cur > info.growthMax) levelInput.value = '1';
  }
  if (hint) {
    hint.textContent = info.customEpic
      ? `已加载自定义史诗 ${info.templateId}「${info.name}」：词条池 ${info.options.length} 个，成长等级 1–${info.growthMax}${info.isSeon ? '（110 仙界）' : '（105 史诗）'}。在下方列表对同一模板点「发邮件」、批量待发清单或快速粘贴发物会自动携带。`
      : `已加载成长史诗 ${info.templateId}「${info.name}」：固定词条，仅设置成长等级 1–${info.growthMax}${info.isSeon ? '（110 仙界）' : '（105 史诗）'}。在下方列表对同一模板点「发邮件」、批量待发清单或快速粘贴发物会自动携带。`;
  }
  updateAdvancedSummary();
}
async function loadCraftEpic() {
  const id = Number($('craft-epic-template')?.value || 0);
  if (!Number.isSafeInteger(id) || id <= 0) { show('请输入有效的史诗模板 ID。', true); return; }
  try {
    const info = await api(`/api/s9a1/epic-options?templateId=${id}`);
    if (info?.error) { show(info.error, true); return; }
    if (!(info?.customEpic || info?.growthCapable)) {
      craftEpic = null; renderCraftEpic();
      show(info?.reason ? `该装备不支持成长等级设置：${info.reason}` : '该装备不是 105/110 可成长史诗。', true);
      return;
    }
    craftEpic = info;
    renderCraftEpic();
    show(info.customEpic
      ? `已加载 ${info.name}（#${info.templateId}）词条池 ${info.options.length} 个，请选择 4 个词条与成长等级。`
      : `已加载成长史诗 ${info.name}（#${info.templateId}）：固定词条，请设置成长等级 1–${info.growthMax}。`);
  } catch (error) { show(error.message, true); }
}
function applyCraftEpicExtras(res, forItem) {
  if (!craftEpic || !forItem || forItem.kind !== 'equipment' || Number(forItem.itemId) !== Number(craftEpic.templateId)) return;
  const { opts, level } = craftEpicSpec();
  if (!Number.isSafeInteger(level) || level < 1 || level > craftEpic.growthMax)
    throw Error(`成长史诗「${craftEpic.name}」成长等级须为 1–${craftEpic.growthMax}。`);
  let finalOpts;
  if (craftEpic.customEpic) {
    if (!opts.every(v => Number.isSafeInteger(v) && v > 0) || new Set(opts).size !== 4)
      throw Error(`自定义史诗「${craftEpic.name}」已加载词条池，请选择 4 个不同词条。`);
    finalOpts = opts;
  } else if (Array.isArray(craftEpic.fixedOptions) && craftEpic.fixedOptions.length === 4) {
    finalOpts = craftEpic.fixedOptions.map(v => Number(v || 0));
  } else {
    finalOpts = [0, 0, 0, 0];
  }
  res.customEpic = { option0: finalOpts[0], option1: finalOpts[1], option2: finalOpts[2], option3: finalOpts[3], growthLevel: level };
  saveCurrentCraftEpic();
}

function readMailExtras(forItem) {
  const sender = ($('mail-sender')?.value || '').trim();
  const title = ($('mail-title')?.value || '').trim();
  const body = ($('mail-body')?.value || '').trim();
  const gold = Number($('mail-gold')?.value || 0);
  const res = {};
  if (sender) res.sender = sender;
  if (title) res.title = title;
  if (body) res.body = body;
  if (gold > 0) res.gold = gold;
  const isEquip = forItem && forItem.kind === 'equipment';
  if (isEquip) {
    const qRaw = ($('craft-quality')?.value || '').trim();
    if (qRaw !== '') res.qualityPercent = Number(qRaw);
    const reinf = Number($('craft-reinforce')?.value || 0);
    if (reinf > 0) res.reinforcement = reinf;
    const forge = Number($('craft-forge')?.value || 0);
    if (forge > 0) res.forge = forge;
    const ampT = Number($('craft-amp-type')?.value || 0);
    const ampV = Number($('craft-amp-val')?.value || 0);
    if (ampT > 0) { res.amplificationType = ampT; res.amplificationValue = ampV; }
    applyCraftEpicExtras(res, forItem);
  }
  return res;
}

function updateAdvancedSummary() {
  const parts = [];
  if (($('mail-sender')?.value || '').trim()) parts.push('自定义发件人');
  if (($('mail-title')?.value || '').trim()) parts.push('自定义标题');
  const gold = Number($('mail-gold')?.value || 0);
  if (gold > 0) parts.push(`金币 ${gold.toLocaleString()}`);
  const q = ($('craft-quality')?.value || '').trim();
  if (q) parts.push(q === '100' ? '最上级100%' : `品级${q}%`);
  const reinf = Number($('craft-reinforce')?.value || 0);
  if (reinf > 0) parts.push(`强化+${reinf}`);
  const forge = Number($('craft-forge')?.value || 0);
  if (forge > 0) parts.push(`锻造+${forge}`);
  const ampT = Number($('craft-amp-type')?.value || 0);
  if ($('craft-amp-val')) $('craft-amp-val').disabled = ampT === 0;
  if (ampT > 0) parts.push(`红字${ampLabels[ampT]}+${Number($('craft-amp-val')?.value || 0)}`);
  if (craftEpic) {
    const { opts, level } = craftEpicSpec();
    if (craftEpic.customEpic) {
      parts.push(craftEpicValid()
        ? `自定义史诗#${craftEpic.templateId} Lv.${level} 词条${opts.join('/')}`
        : `自定义史诗#${craftEpic.templateId}（待选词条）`);
    } else {
      parts.push(craftEpicValid()
        ? `成长史诗#${craftEpic.templateId} Lv.${level}`
        : `成长史诗#${craftEpic.templateId}（待设成长等级）`);
    }
  }
  if ($('mail-advanced-summary')) $('mail-advanced-summary').textContent = parts.length ? parts.join(' · ') : '默认普通邮件';
  if ($('send-gold-only')) $('send-gold-only').disabled = !canDeliver() || !selectedIds.size || !(Number.isSafeInteger(gold) && gold > 0);
  if ($('cart-extra-hint') && batchCart.length) {
    $('cart-extra-hint').textContent = parts.length
      ? `发送时将自动应用当前高级设置：${parts.join(' · ')}（装备打造仅对装备类物品生效）。`
      : '一键并发发送给所有已勾选角色，无需逐条等待。';
  }
}

// ===== 左侧聚焦卡片与角色列表 =====
function updateFocusCard() {
  const ch = focusedCharacter();
  const onInfo = ch ? onlineMap.get(ch.characterId) : null;
  if ($('focus-dot')) $('focus-dot').classList.toggle('on', !!onInfo);
  if ($('focus-scene')) {
    $('focus-scene').textContent = ch ? (onInfo ? onInfo.scene : '离线') : '未选择';
    $('focus-scene').classList.toggle('on', !!onInfo);
  }
  if ($('focus-name')) $('focus-name').textContent = ch ? `${ch.name} · Lv.${ch.level}` : '点击下方角色名聚焦';
  if ($('focus-meta')) {
    $('focus-meta').textContent = ch
      ? `#${ch.characterId} · 账号 ${ch.account ?? '未知'} · ${jobText(ch.job)}`
      : '用于单角色资产检视、删邮、货币/疲劳/契约运维';
  }
  const label = ch ? `${ch.name} (#${ch.characterId} · 账号 ${ch.account} · ${jobText(ch.job)} Lv.${ch.level})` : '未选择（请在左侧点击一个角色名或先勾选单个角色）';
  if ($('maint-target-label')) $('maint-target-label').textContent = '当前聚焦角色：' + label;
  if ($('inspect-target-label')) {
    $('inspect-target-label').textContent = ch
      ? '当前检视目标：' + label
      : '请在左侧点击任意角色名，实时读取在线/离线完整资产、穿戴装备（含 110 词条与融合）、背包、仓库与邮箱。';
  }
}

function visibleCharacters() {
  const filter = ($('character-filter')?.value || '').trim().toLocaleLowerCase();
  const onlyOn = !!$('filter-online-only')?.checked;
  return directory.filter(row => {
    if (onlyOn && !onlineMap.has(row.characterId)) return false;
    if (!filter) return true;
    const hay = `${row.name} ${row.account ?? ''} ${row.characterId} ${row.level} ${row.job} ${jobText(row.job)}`.toLocaleLowerCase();
    return hay.includes(filter);
  });
}

function renderCharacters(preserveScroll = true) {
  const panel = $('characters');
  if (!panel) return;
  const prevScroll = preserveScroll ? (panel.scrollTop || 0) : 0;
  panel.replaceChildren();
  const rows = visibleCharacters();
  for (const row of rows) {
    const onInfo = onlineMap.get(row.characterId);
    const wrap = document.createElement('div');
    wrap.className = 's9-character' + (focusedCharId === row.characterId ? ' focused' : '');
    wrap.dataset.charId = String(row.characterId);

    const check = document.createElement('input');
    check.type = 'checkbox';
    check.checked = selectedIds.has(row.characterId);
    check.disabled = !canSelectCharacters();
    check.onchange = () => {
      if (check.checked) {
        selectedIds.add(row.characterId);
        if (!focusedCharId) setFocusedCharacter(row.characterId, false);
      } else {
        selectedIds.delete(row.characterId);
      }
      updateSelectionStats();
      updateFocusCard();
      updateSendButtons();
    };

    const body = document.createElement('div');
    body.className = 's9-char-body';
    body.onclick = () => setFocusedCharacter(row.characterId, activePane === 'pane-inspect');
    body.ondblclick = () => { setFocusedCharacter(row.characterId, false); switchPane('pane-inspect'); };

    const top = document.createElement('div');
    top.className = 's9-char-top';
    const dot = document.createElement('span');
    dot.className = 's9-dot' + (onInfo ? ' on' : '');
    const name = document.createElement('strong');
    name.textContent = `${row.name} · Lv.${row.level}`;
    const scene = document.createElement('span');
    scene.className = 's9-scene-tag' + (onInfo ? ' on' : '');
    scene.textContent = onInfo ? onInfo.scene : '离线';
    top.append(dot, name, scene);

    const detail = document.createElement('small');
    detail.textContent = `#${row.characterId} · ${row.account ?? '账号未知'} · ${jobText(row.job)}`;
    body.append(top, detail);
    wrap.append(check, body);
    panel.append(wrap);
  }
  if (!panel.children.length) {
    panel.textContent = directory.length
      ? ($('filter-online-only')?.checked ? '当前没有匹配的在线角色。' : '没有匹配角色。')
      : state?.directoryStatus === 'Ready' ? '当前逻辑库没有角色。'
      : state?.storageError ? `数据库连接未就绪：${state.storageError}`
      : directoryMessages[state?.directoryStatus] || '正在读取角色…';
  }
  if (preserveScroll) panel.scrollTop = prevScroll;
  updateSelectionStats();
  updateFocusCard();
  updateSendButtons();
}

function patchOnlineBadgesInPlace() {
  const panel = $('characters');
  if (!panel) return;
  panel.querySelectorAll('div').forEach(el => {
    if (!el.dataset?.charId) return;
    const id = Number(el.dataset.charId);
    const onInfo = onlineMap.get(id);
    const dot = el.querySelector?.('.s9-dot');
    const scene = el.querySelector?.('.s9-scene-tag');
    if (dot) dot.classList.toggle('on', !!onInfo);
    if (scene) {
      scene.classList.toggle('on', !!onInfo);
      scene.textContent = onInfo ? onInfo.scene : '离线';
    }
  });
  updateFocusCard();
}

function setFocusedCharacter(charId, loadNow = true) {
  focusedCharId = charId;
  $('characters')?.querySelectorAll('div').forEach(el => {
    if (el.dataset?.charId) el.classList.toggle('focused', Number(el.dataset.charId) === charId);
  });
  updateFocusCard();
  updateJobInfo();
  if (jobCatalog) renderJobSelects(true);
  updateSendButtons();
  const ch = focusedCharacter();
  if (loadNow && ch) loadInspect(ch.characterId);
}

function updateSelectionStats() {
  const accounts = new Set(selectedCharacters().map(row => row.account).filter(a => a !== undefined && a !== null && String(a).trim() !== ''));
  if ($('selection-count')) $('selection-count').textContent = `已选 ${selectedIds.size} 角色 · ${accounts.size} 账号`;
}

function updateSendButtons() {
  const ready = canDeliver();
  $('items')?.querySelectorAll('button').forEach(button => {
    if (button.dataset?.action === 'cart') { button.disabled = busy; return; }
    const unsupported = button.dataset?.custom === 'true' && !customTemplate(Number(button.dataset.templateId));
    button.disabled = !ready || !selectedIds.size || unsupported;
    if (button.dataset?.custom === 'true') {
      button.title = unsupported ? '此模板未支持定制，或定制索引不可用；请更新索引后刷新。' : '指定词条和数值后，通过邮件领取。';
    }
  });
  $('items')?.querySelectorAll('small').forEach(hint => {
    if (hint.dataset?.templateId) {
      hint.textContent = customTemplate(Number(hint.dataset.templateId)) ? '指定属性 · 邮件领取' : '未支持定制；需有效索引中注册此模板';
    }
  });
  if ($('credit-submit')) $('credit-submit').disabled = !ready || !selectedIds.size;
  const customReady = customTemplates().length > 0;
  if ($('weiyang-template')) $('weiyang-template').disabled = !ready || !customReady;
  if ($('weiyang-count')) $('weiyang-count').disabled = !ready || !customTemplate();
  $('weiyang-slots')?.querySelectorAll('select,input').forEach(input => { input.disabled = !ready || !customTemplate(); });
  if ($('weiyang-submit')) $('weiyang-submit').disabled = !ready || !selectedIds.size || !customTemplate();
  if ($('epic-submit')) updateEpicSubmit();
  if ($('select-visible')) $('select-visible').disabled = !canSelectCharacters() || !directory.length;
  if ($('clear-selection')) $('clear-selection').disabled = busy || !selectedIds.size;
  $('characters')?.querySelectorAll('input').forEach(input => { input.disabled = !canSelectCharacters(); });

  if ($('cart-send')) $('cart-send').disabled = !ready || !selectedIds.size || !batchCart.length;
  if ($('cart-clear')) $('cart-clear').disabled = busy || !batchCart.length;
  if ($('graduation-send')) $('graduation-send').disabled = !ready || !focusedCharacter() || busy;
  if ($('paste-send-now')) $('paste-send-now').disabled = !ready || !selectedIds.size || !state?.ready;
  if ($('paste-add-cart')) $('paste-add-cart').disabled = busy || !state?.ready;
  updateTableBatchBar();

  const chapterReady = state?.clientVersion === '110' && questChapters.length > 0;
  if ($('quest-chapter-panel')) $('quest-chapter-panel').hidden = state?.clientVersion !== '110';
  if ($('quest-chapter-select')) $('quest-chapter-select').disabled = !ready || !chapterReady;
  if ($('quest-chapter-submit')) $('quest-chapter-submit').disabled = !ready || !chapterReady || !selectedIds.size || !$('quest-chapter-select').value;

  const focused = focusedCharacter();
  if ($('focus-goto-inspect')) $('focus-goto-inspect').disabled = !focused;
  if ($('focus-goto-maint')) $('focus-goto-maint').disabled = !focused;
  if ($('inspect-refresh')) $('inspect-refresh').disabled = !ready || !focused;
  if ($('inspect-goto-maint')) $('inspect-goto-maint').disabled = !focused;
  if ($('maint-wallet-submit')) $('maint-wallet-submit').disabled = !ready || !focused;
  if ($('maint-fatigue-submit')) $('maint-fatigue-submit').disabled = !ready || !focused;
  if ($('maint-contract-submit')) $('maint-contract-submit').disabled = !ready || !focused;
  if ($('maint-level-submit')) $('maint-level-submit').disabled = !ready || !focused || busy;
  if ($('maint-skill-submit')) $('maint-skill-submit').disabled = !ready || !focused;
  if ($('maint-job-submit')) $('maint-job-submit').disabled = !ready || !focused;
  if ($('usable-job-only')) {
    $('usable-job-only').disabled = !focused;
    if (!focused && $('usable-job-only').checked) $('usable-job-only').checked = false;
    $('usable-job-only').title = focused
      ? `只显示「${focused.name}」（${jobText(focused.job)}）可穿戴的装备（已按装备 usable job 过滤）`
      : '请先在左侧点选一个角色，再启用职业可用过滤';
  }
  if ($('copy-char-submit')) $('copy-char-submit').disabled = !ready || !focused;
  if ($('maint-fill-collectbox')) $('maint-fill-collectbox').disabled = !ready || !focused || busy;
  if ($('maint-fill-runes')) $('maint-fill-runes').disabled = !ready || !focused || busy;
  if ($('maint-fill-storage')) $('maint-fill-storage').disabled = !ready || !focused || busy;
  if ($('maint-unlock-slots')) $('maint-unlock-slots').disabled = !ready || !focused || busy;
  if ($('notice-submit')) $('notice-submit').disabled = !state?.serverRunning || busy;
  updateMailDeleteButtons();
  updateAdvancedSummary();
  renderFavs();
}

// ===== 分类树加载与渲染 =====
const kindLabels = { '': '全部物品', equipment: '装备', stackable: '消耗品 / 材料' };
const equipTagOrder = ['weapon', 'coat', 'shoulder', 'pants', 'shoes', 'waist', 'amulet', 'wrist', 'ring', 'support', 'magic stone', 'earring', 'title name', 'creature', 'artifact red', 'artifact blue', 'artifact green', 'hat avatar', 'hair avatar', 'face avatar', 'breast avatar', 'coat avatar', 'pants avatar', 'waist avatar', 'shoes avatar', 'skin avatar', 'aurora avatar', 'weapon avatar', 'skin', 'aurora', 'hair', 'hat', 'face', 'neck'];
const stackTagOrder = ['waste', 'enchant waste', 'material', 'recipe', 'quest', 'material expert job', 'booster', 'booster selection', 'usable cera package', 'card', 'upgrade card', 'upgrade bead', 'emblem', 'avatar emblem', 'flag', 'flag gem', 'talisman', 'rune', 'contract', 'feed', 'etc', 'throw', 'legacy', 'stackable'];
const subOrder = ['ssword', 'katana', 'club', 'hsword', 'beamsword', 'knuckle', 'gauntlet', 'claw', 'boxglove', 'tonfa', 'revolver', 'bowgun', 'automatic', 'musket', 'hcannon', 'spear', 'pole', 'rod', 'staff', 'broom', 'cross', 'rosary', 'totem', 'scythe', 'axe', 'dagger', 'twinsword', 'wand', 'chakraweapon', 'pike', 'longlance', 'halberd', 'beamspear', 'javelin', 'lblade', 'odachi', 'sblade', 'kodachi', 'mswd', 'coreswd', 'shield', 'longbow', 'lyra_bow', 'ether_bow', 'arbalest'];
const treeKeyOf = (level, kindKey, tagKey, subKey) =>
  level === 'k' ? `k:${kindKey}` : level === 't' ? `t:${kindKey}:${tagKey}` : `s:${kindKey}:${tagKey}:${subKey}`;
const kindLabel = k => kindLabels[k] || tagText(k);

function sortedTreeChildren(nodes, order) {
  if (!Array.isArray(nodes) || !nodes.length) return [];
  const rank = key => { const i = order.indexOf(key); return i < 0 ? 9999 : i; };
  return [...nodes].sort((a, b) => rank(a.key) - rank(b.key) || (b.real - a.real) || String(a.key).localeCompare(String(b.key)));
}

function toggleTreeExpanded(key, expand) {
  if (expand) categoryExpanded.add(key); else categoryExpanded.delete(key);
  writeJsonStorage(TREE_EXPAND_KEY, [...categoryExpanded]);
  renderCategoryTree();
}

function selectCategory(nextKind, nextTag = '', nextSub = '') {
  kind = nextKind || '';
  filterTag = nextTag || '';
  filterSub = nextSub || '';
  if (kind) categoryExpanded.add(treeKeyOf('k', kind));
  if (kind && filterTag) categoryExpanded.add(treeKeyOf('t', kind, filterTag));
  writeJsonStorage(TREE_EXPAND_KEY, [...categoryExpanded]);
  renderCategoryTree();
  if (state?.ready) search(0);
}

function updateCategoryCrumb() {
  const crumb = $('cat-crumb'), reset = $('cat-reset');
  const parts = (!kind && !filterTag && !filterSub)
    ? ['全部分类']
    : [kind ? kindLabel(kind) : '全部物品', ...(filterTag ? [tagText(filterTag)] : []), ...(filterSub ? [subText(filterSub)] : [])];
  if (crumb) {
    crumb.replaceChildren();
    parts.forEach((part, i) => {
      if (i) { const sep = document.createElement('span'); sep.className = 's9-cat-crumb-sep'; sep.textContent = '›'; crumb.append(sep); }
      crumb.append(document.createTextNode(part));
    });
  }
  if (reset) reset.hidden = !(kind || filterTag || filterSub);
}

function renderCategoryTree() {
  const host = $('cat-tree');
  if (!host) return;
  host.replaceChildren();
  updateCategoryCrumb();
  if (!categoryTree.length) {
    const empty = document.createElement('div');
    empty.className = 's9-tree-empty';
    empty.textContent = categoriesLoaded ? '暂无可用分类' : '分类加载中，等待索引就绪…';
    host.append(empty);
    return;
  }
  // 自动展开当前选中项所在路径
  if (kind) categoryExpanded.add(treeKeyOf('k', kind));
  if (kind && filterTag) categoryExpanded.add(treeKeyOf('t', kind, filterTag));

  const totalReal = categoryTree.reduce((s, n) => s + (n.real || 0), 0);
  const totalAll = categoryTree.reduce((s, n) => s + (n.total || 0), 0);

  const makeRow = ({ label, count, total, active, caretText, onToggle, onSelect, favActive, onFav }) => {
    const row = document.createElement('div');
    row.className = 's9-tree-row' + (active ? ' active' : '');
    const caret = document.createElement('span');
    caret.className = 's9-tree-caret' + (caretText ? '' : ' leaf');
    caret.textContent = caretText || '';
    if (onToggle) {
      caret.title = caretText === '▾' ? '折叠' : '展开';
      caret.onclick = ev => { ev.stopPropagation(); onToggle(); };
    }
    const text = document.createElement('span');
    text.className = 's9-tree-label';
    text.textContent = label;
    text.title = label;
    row.append(caret, text);
    if (onFav) {
      const fav = document.createElement('span');
      fav.className = 's9-tree-fav' + (favActive ? ' on' : '');
      fav.textContent = favActive ? '★' : '☆';
      fav.title = favActive ? '取消常用分类' : '设为常用分类';
      fav.onclick = ev => { ev.stopPropagation(); onFav(); };
      row.append(fav);
    }
    if (count !== undefined && count !== null) {
      const cnt = document.createElement('span');
      cnt.className = 's9-tree-count';
      cnt.textContent = String(count);
      cnt.title = `实际 ${count} 项` + ((total ?? 0) > count ? ` · 含占位模板共 ${total} 项` : '');
      row.append(cnt);
    }
    row.onclick = ev => { if (ev.target === caret) return; onSelect(); };
    return row;
  };

  const sameFav = (a, b) => (a.kind || '') === (b.kind || '') && (a.tag || '') === (b.tag || '') && (a.sub || '') === (b.sub || '');
  const toggleFav = entry => {
    if (treeFavorites.some(row => sameFav(row, entry))) treeFavorites = treeFavorites.filter(row => !sameFav(row, entry));
    else treeFavorites.push(entry);
    writeJsonStorage(TREE_FAV_KEY, treeFavorites);
    renderCategoryTree();
  };

  const appendNode = (list, node, level, parentKind, parentTag) => {
    const li = document.createElement('li');
    const key = level === 'k' ? treeKeyOf('k', node.key)
      : level === 't' ? treeKeyOf('t', parentKind, node.key)
      : treeKeyOf('s', parentKind, parentTag, node.key);
    const children = level === 'k'
      ? sortedTreeChildren(node.children, parentKind === undefined ? (node.key === 'equipment' ? equipTagOrder : stackTagOrder) : [])
      : level === 't' ? sortedTreeChildren(node.children, subOrder) : [];
    const expanded = categoryExpanded.has(key);
    const active = level === 'k' ? (kind === node.key && filterTag === '' && filterSub === '')
      : level === 't' ? (kind === parentKind && filterTag === node.key && filterSub === '')
      : (kind === parentKind && filterTag === parentTag && filterSub === node.key);
    const label = level === 'k' ? kindLabel(node.key) : level === 't' ? tagText(node.key) : (subText(node.key) || node.key);
    const favEntry = level === 'k' ? { kind: node.key, tag: '', sub: '', label }
      : level === 't' ? { kind: parentKind, tag: node.key, sub: '', label }
      : { kind: parentKind, tag: parentTag, sub: node.key, label };
    const row = makeRow({
      label, count: node.real ?? 0, total: node.total ?? 0, active,
      caretText: children.length ? (expanded ? '▾' : '▸') : '',
      onToggle: children.length ? () => toggleTreeExpanded(key, !expanded) : null,
      onSelect: () => level === 'k' ? selectCategory(node.key, '', '')
        : level === 't' ? selectCategory(parentKind, node.key, '')
        : selectCategory(parentKind, parentTag, node.key),
      favActive: treeFavorites.some(f => sameFav(f, favEntry)),
      onFav: () => toggleFav(favEntry)
    });
    li.append(row);
    if (children.length && expanded) {
      const ul = document.createElement('ul');
      ul.className = 's9-tree-children';
      for (const child of children) appendNode(ul, child, level === 'k' ? 't' : 's', level === 'k' ? node.key : parentKind, level === 'k' ? undefined : node.key);
      li.append(ul);
    }
    list.append(li);
  };

  const rootList = document.createElement('ul');
  rootList.className = 's9-tree-list';
  const rootLi = document.createElement('li');
  rootLi.append(makeRow({
    label: '全部物品', count: totalReal, total: totalAll,
    active: !kind && !filterTag && !filterSub, caretText: '',
    onSelect: () => selectCategory('', '', '')
  }));
  rootList.append(rootLi);
  if (treeFavorites.length) {
    const sep = document.createElement('li'); sep.className = 's9-tree-sep'; sep.textContent = '常用分类';
    rootList.append(sep);
    for (const f of treeFavorites) {
      const li = document.createElement('li');
      const active = kind === (f.kind || '') && filterTag === (f.tag || '') && filterSub === (f.sub || '');
      li.append(makeRow({
        label: f.label || kindLabel(f.kind), count: null, active, caretText: '',
        onSelect: () => selectCategory(f.kind || '', f.tag || '', f.sub || ''),
        favActive: true, onFav: () => toggleFav(f)
      }));
      rootList.append(li);
    }
  }
  for (const kNode of categoryTree) appendNode(rootList, kNode, 'k', undefined, undefined);
  host.append(rootList);
}

async function loadCategories() {
  if (!state?.ready) return;
  try {
    const data = await api('/api/s9a1/categories');
    if (!Array.isArray(data?.tags)) return;
    categoriesLoaded = true;
    if (Array.isArray(data.kinds) && data.kinds.length) {
      categoryTree = data.kinds;
    } else {
      const byKind = new Map();
      for (const t of data.tags) {
        if (!byKind.has(t.kind)) byKind.set(t.kind, []);
        byKind.get(t.kind).push({ key: t.key, total: t.total, real: t.real, children: [] });
      }
      categoryTree = [...byKind.entries()].map(([k, children]) => ({
        key: k, total: children.reduce((s, c) => s + c.total, 0), real: children.reduce((s, c) => s + c.real, 0), children
      }));
    }
    if (!categoryTreeInitialized) {
      if (!categoryExpanded.size) for (const n of categoryTree) categoryExpanded.add(treeKeyOf('k', n.key));
      writeJsonStorage(TREE_EXPAND_KEY, [...categoryExpanded]);
      categoryTreeInitialized = true;
    }
    renderCategoryTree();
  } catch { /* ignore when catalog warming up */ }
}

// ===== 110 级主线章节定位 =====
async function loadQuestChapters() {
  if (state?.clientVersion !== '110') { questChapters = []; return; }
  if (questChaptersLoaded && questChapters.length) return;
  try {
    const data = await api('/api/s9a1/quest-chapters');
    if (!Array.isArray(data?.chapters)) return;
    questChapters = data.chapters;
    questChaptersLoaded = true;
    const select = $('quest-chapter-select');
    if (select) {
      const current = select.value;
      select.replaceChildren();
      for (const ch of questChapters) {
        const option = document.createElement('option');
        option.value = ch.key;
        option.textContent = ch.label;
        select.append(option);
      }
      select.value = questChapters.some(ch => ch.key === current) ? current : (questChapters[0]?.key || '');
      updateQuestChapterSummary();
    }
  } catch { /* ignore transient error */ }
}

function updateQuestChapterSummary() {
  const select = $('quest-chapter-select'), summary = $('quest-chapter-summary');
  if (!select || !summary) return;
  const hit = questChapters.find(ch => ch.key === select.value);
  summary.textContent = hit
    ? `${hit.summary}。写入真实已完成任务并实时刷新游戏内任务栏（须角色在线且在城镇）。`
    : '清空目标章节前的所有前置主线（含 Lv.1~109 过去主线）并实时刷新任务栏，角色须在线且位于城镇。';
}

async function applyQuestChapter() {
  if (!canDeliver()) return;
  const select = $('quest-chapter-select');
  const chapter = questChapters.find(ch => ch.key === select?.value);
  if (!chapter) { show('请先选择目标主线章节。', true); return; }
  const targets = selectedCharacters();
  if (!targets.length) { show('请先在左侧勾选至少 1 个角色。', true); return; }
  if (!confirm(`确定为 ${targets.length} 个角色执行 110 级主线章节定位？\n目标：${chapter.label}\n${chapter.summary}\n角色：${targets.slice(0, 8).map(r => `${r.name} (#${r.characterId})`).join('、')}${targets.length > 8 ? ` 等 ${targets.length} 人` : ''}`)) return;
  busy = true;
  updateSendButtons();
  const okList = [], failList = [];
  try {
    for (const row of targets) {
      try {
        const res = await api('/api/s9a1/quest-chapter', {
          characterId: row.characterId,
          chapterKey: chapter.key,
          requestId: GmBatch.randomUuid(),
          sourceIdentity: state.sourceIdentity
        });
        okList.push(`${row.name}（清理前置 ${res.clearedQuests}）`);
      } catch (err) {
        failList.push(`${row.name}：${err.message}`);
      }
    }
    const lines = [];
    if (okList.length) lines.push(`主线定位成功（${chapter.label}）：${okList.join('、')}`);
    if (failList.length) lines.push(`失败（${failList.length}）：${failList.join('；')}`);
    show(lines.join('\n'), failList.length > 0);
  } finally {
    busy = false;
    updateSendButtons();
  }
}

// ===== 未央定制 =====
function renderWeiyangCatalog() {
  const templates = customTemplates();
  if ($('weiyang-status')) {
    $('weiyang-status').textContent = templates.length
      ? `定制索引已就绪 · ${templates.length} 个可发模板 · 仅邮件领取`
      : '定制索引不可用或没有已支持模板，请更新索引后刷新。普通物品和点券仍可使用。';
  }
  const signature = JSON.stringify([state?.sourceIdentity, templates]);
  if (signature !== weiyangSignature && $('weiyang-template')) {
    weiyangSignature = signature;
    const selected = $('weiyang-template').value;
    $('weiyang-template').replaceChildren();
    const placeholder = document.createElement('option'); placeholder.value = ''; placeholder.textContent = '请选择已支持的模板'; $('weiyang-template').append(placeholder);
    for (const template of templates) {
      const option = document.createElement('option'); option.value = String(template.templateId);
      option.textContent = `${template.name} (#${template.templateId}) · ${template.subType === 0 ? '辟邪玉' : '玉荣'} · ${rarities[template.rarity] || template.rarity}`;
      $('weiyang-template').append(option);
    }
    $('weiyang-template').value = templates.some(row => String(row.templateId) === selected) ? selected : '';
    renderWeiyangSlots();
  }
  updateSendButtons();
}

async function loadWeiyangCatalog() {
  const identity = state?.sourceIdentity;
  try {
    const catalog = await api('/api/s9a1/weiyang');
    if (identity !== state?.sourceIdentity) return;
    weiyangCatalog = catalog;
  } catch { weiyangCatalog = null; }
  renderWeiyangCatalog();
}

function renderWeiyangSlots() {
  const panel = $('weiyang-slots'), template = customTemplate();
  if (!panel) return;
  panel.replaceChildren();
  if (!template) { updateSendButtons(); return; }
  template.slots.forEach((slot, index) => {
    const field = document.createElement('fieldset'); field.className = `s9-weiyang-slot s9-mounting-${slot.mountingId}`;
    const legend = document.createElement('legend'); legend.textContent = `第 ${index + 1} 槽 · ${slot.label || GmBatch.mountingLabels[slot.mountingId]}`;
    const label = document.createElement('label'); label.textContent = '词条';
    const select = document.createElement('select'); select.required = true; select.setAttribute('aria-label', legend.textContent + '词条');
    const placeholder = document.createElement('option'); placeholder.value = ''; placeholder.textContent = '请选择词条'; select.append(placeholder);
    for (const option of slot.options) {
      const choice = document.createElement('option'); choice.value = String(option.typeId); choice.textContent = option.label || option.key; select.append(choice);
    }
    select.value = ''; label.append(select);
    const valueLabel = document.createElement('label'); valueLabel.textContent = '原生数值';
    const value = document.createElement('input'); value.type = 'number'; value.step = '1'; value.required = true; value.setAttribute('aria-label', legend.textContent + '原生整数数值'); valueLabel.append(value);
    const hint = document.createElement('small'); hint.className = 'hint'; hint.textContent = '选择词条后显示 PVF 允许范围，0 不合法。';
    select.onchange = () => {
      const option = slot.options.find(option => option.typeId === Number(select.value));
      value.value = ''; value.min = option ? String(option.minimum) : ''; value.max = option ? String(option.maximum) : '';
      hint.textContent = option ? `PVF 允许范围 ${option.minimum}–${option.maximum} · 整数 · 0 不合法` : '请选择词条。';
    };
    field.append(legend, label, valueLabel, hint); panel.append(field);
  });
  updateSendButtons();
}

function openWeiyang(templateId) {
  if (!customTemplate(templateId) || !canDeliver()) return;
  switchPane('pane-weiyang');
  $('weiyang-template').value = String(templateId);
  renderWeiyangSlots();
  $('weiyang-panel')?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  $('weiyang-template')?.focus?.();
}

async function createWeiyangGrant() {
  if (!canDeliver()) return;
  try {
    const template = customTemplate();
    if (!template) throw Error('定制模板不可用，请更新索引后刷新。');
    const selects = $('weiyang-slots').querySelectorAll('select'), values = $('weiyang-slots').querySelectorAll('input');
    const spec = { state: Object.fromEntries(GmBatch.slotNames.map((key, index) => [key, template.slots[index] ?
      { typeId: Number(selects[index].value), value: Number(values[index].value), mountingId: template.slots[index].mountingId } : null])) };
    const count = Number($('weiyang-count').value);
    const batch = GmBatch.createBatch({ kind: 'mail', characters: selectedCharacters(), sourceIdentity: state.sourceIdentity,
      templateId: template.templateId, name: template.name, count, weiyang: spec, weiyangCatalog, existing: records() });
    if (!confirm(`向 ${batch.length} 个角色各发送一封定制邮件？\n${template.name} (#${template.templateId}) · ${rarities[template.rarity] || template.rarity}\n每个角色 ${count} 件 · 共 ${count * batch.length} 件\n${batch[0].configuration}\n${targetPreview(batch)}\n需在游戏内领取。以上词条与原生数值用于每一件附件；到账以邮件保存并回读的确认回执为准。`)) return;
    await runBatch(batch, { useMailBatch: false });
  } catch (error) { show(error.message, true); }
}

// ===== 自定义史诗定制 =====
let epicCatalog = null;

function updateEpicSubmit() {
  const btn = $('epic-submit');
  if (!btn) return;
  const selects = [...($('epic-slots')?.querySelectorAll('select') || [])];
  const options = selects.map(s => Number(s.value || 0));
  const level = Number($('epic-growth-level')?.value || 0);
  const maxLevel = epicCatalog ? epicCatalog.growthMax : 0;
  const isCustom = !!epicCatalog?.customEpic;
  const optionsOk = isCustom
    ? (options.length === 4 && options.every(v => Number.isSafeInteger(v) && v > 0) && new Set(options).size === 4)
    : true;
  const ok = !!epicCatalog && (epicCatalog.customEpic || epicCatalog.growthCapable) && optionsOk
    && Number.isSafeInteger(level) && level >= 1 && level <= maxLevel;
  btn.disabled = !ok || !selectedIds.size || busy;
}

function renderEpicPanel() {
  const panel = $('epic-slots');
  if (!panel) return;
  panel.replaceChildren();
  const info = epicCatalog;
  const fixedNote = $('epic-fixed-note');
  if (!info) { if (fixedNote) fixedNote.hidden = true; updateEpicSubmit(); return; }
  if (info.customEpic) {
    if (fixedNote) fixedNote.hidden = true;
    for (let i = 0; i < 4; i++) {
      const field = document.createElement('fieldset'); field.className = 's9-weiyang-slot';
      const legend = document.createElement('legend'); legend.textContent = `第 ${i + 1} 词条`;
      const label = document.createElement('label'); label.textContent = '词条 ID';
      const select = document.createElement('select'); select.required = true;
      const ph = document.createElement('option'); ph.value = ''; ph.textContent = '请选择词条'; select.append(ph);
      for (const opt of info.options) {
        const optLabel = info.optionLabels?.[String(opt)] || '';
        const o = document.createElement('option'); o.value = String(opt);
        o.textContent = optLabel ? `词条 ${opt} · ${optLabel}` : `词条 ${opt}`;
        if (optLabel) o.title = optLabel;
        select.append(o);
      }
      select.onchange = updateEpicSubmit;
      label.append(select);
      field.append(legend, label);
      panel.append(field);
    }
  } else {
    const fixed = Array.isArray(info.fixedOptions) ? info.fixedOptions.filter(v => v > 0) : [];
    if (fixedNote) {
      fixedNote.hidden = false;
      fixedNote.textContent = fixed.length
        ? `固定词条史诗（不可改词条）：${fixed.map(id => `词条 ${id}${info.fixedOptionLabels?.[String(id)] ? ' · ' + info.fixedOptionLabels[String(id)] : ''}`).join(' / ')}`
        : '固定词条成长史诗：词条由装备模板固定/系统默认生成，只需设置成长等级。';
    }
  }
  const levelInput = $('epic-growth-level');
  if (levelInput) {
    levelInput.min = '1';
    levelInput.max = String(info.growthMax);
    const cur = Number(levelInput.value || 0);
    if (!Number.isSafeInteger(cur) || cur < 1 || cur > info.growthMax) levelInput.value = '1';
  }
  if ($('epic-status')) {
    $('epic-status').textContent = info.customEpic
      ? `已加载自定义史诗 ${info.templateId}「${info.name}」：词条池 ${info.options.length} 个，成长等级 1–${info.growthMax}${info.isSeon ? '（110 仙界）' : '（105 史诗）'}`
      : `已加载成长史诗 ${info.templateId}「${info.name}」：固定词条，仅可设置成长等级 1–${info.growthMax}${info.isSeon ? '（110 仙界）' : '（105 史诗）'}`;
  }
  const submitBtn = $('epic-submit');
  if (submitBtn) submitBtn.textContent = info.customEpic ? '向所选角色发送定制史诗' : '向所选角色发送成长史诗';
  updateEpicSubmit();
}

async function openEpic(templateId, catalogInfo = null) {
  if (!canDeliver()) return;
  try {
    const info = catalogInfo || await api(`/api/s9a1/epic-options?templateId=${Number(templateId)}`);
    if (info?.error) { show(info.error, true); return; }
    if (!(info?.customEpic || info?.growthCapable)) {
      show(info?.reason ? `该装备不支持成长等级设置：${info.reason}` : '该装备不是 105/110 可成长史诗。', true);
      return;
    }
    epicCatalog = info;
    if ($('epic-template-id')) $('epic-template-id').value = String(info.templateId);
    switchPane('pane-epic');
    renderEpicPanel();
    $('epic-panel')?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  } catch (error) { show(error.message, true); }
}

async function createEpicGrant() {
  if (!canDeliver() || !epicCatalog) return;
  try {
    const info = epicCatalog;
    const selects = [...($('epic-slots')?.querySelectorAll('select') || [])];
    let options;
    if (info.customEpic) {
      options = selects.map(s => Number(s.value || 0));
      if (options.length !== 4 || options.some(v => !Number.isSafeInteger(v) || v < 1) || new Set(options).size !== 4)
        throw Error('请选择 4 个不同的词条。');
    } else if (Array.isArray(info.fixedOptions) && info.fixedOptions.length === 4) {
      options = info.fixedOptions.map(v => Number(v || 0));
    } else {
      options = [0, 0, 0, 0];
    }
    const growthLevel = Number($('epic-growth-level')?.value || 0);
    if (!Number.isSafeInteger(growthLevel) || growthLevel < 1 || growthLevel > info.growthMax)
      throw Error(`成长等级须为 1–${info.growthMax}。`);
    const spec = { option0: options[0], option1: options[1], option2: options[2], option3: options[3], growthLevel };
    const batch = GmBatch.createBatch({
      kind: 'mail', characters: selectedCharacters(), sourceIdentity: state.sourceIdentity,
      templateId: info.templateId, name: info.name, count: 1, customEpic: spec, existing: records()
    });
    if (!batch.length) throw Error('请先在左侧勾选至少 1 个角色。');
    const optionLine = info.customEpic
      ? `成长等级 Lv.${growthLevel} · 词条 ${options.join(' / ')}`
      : `成长等级 Lv.${growthLevel}` + (options.some(v => v > 0) ? ` · 固定词条 ${options.filter(v => v > 0).join(' / ')}` : '');
    if (!confirm(`向 ${batch.length} 个角色各发送一封${info.customEpic ? '自定义' : '成长'}史诗邮件？\n${info.name} (#${info.templateId})\n`
      + `${optionLine}\n${targetPreview(batch)}\n需在游戏内领取。`)) return;
    await runBatch(batch, { useMailBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

// ===== 最近搜索 =====
function renderRecentSearches() {
  const host = $('recent-searches');
  if (!host) return;
  host.replaceChildren();
  if (!recentSearches.length) { host.hidden = true; return; }
  host.hidden = false;
  const label = document.createElement('span'); label.textContent = '最近搜索：'; host.append(label);
  for (const term of recentSearches) {
    const chip = document.createElement('button');
    chip.type = 'button'; chip.className = 's9-recent-chip'; chip.textContent = term;
    chip.title = `再次搜索：${term}`;
    chip.onclick = () => { if ($('search-input')) $('search-input').value = term; search(0); };
    host.append(chip);
  }
  const clear = document.createElement('button');
  clear.type = 'button'; clear.className = 's9-recent-chip'; clear.textContent = '清空';
  clear.onclick = () => { recentSearches = []; writeJsonStorage(RECENT_SEARCH_KEY, recentSearches); renderRecentSearches(); };
  host.append(clear);
}
function rememberSearch(term) {
  const t = (term || '').trim();
  if (!t) return;
  recentSearches = [t, ...recentSearches.filter(x => x !== t)].slice(0, 10);
  writeJsonStorage(RECENT_SEARCH_KEY, recentSearches);
  renderRecentSearches();
}

// ===== 物品检索与邮件发放 =====
async function search(at = 0) {
  if (!state?.ready) { show('请等待物品索引加载完成。', true); return; }
  const epoch = ++searchEpoch;
  const pageSize = Number($('page-size')?.value) || 20;
  const searchText = ($('search-input')?.value || '').trim();
  const query = new URLSearchParams({
    q: searchText,
    kind,
    tag: filterTag,
    sub: filterSub,
    real: $('real-only')?.checked === false ? '0' : '1',
    sort: $('sort-by')?.value || 'id',
    limit: String(pageSize),
    offset: String(at * pageSize),
    minLevel: $('min-level')?.value || '0',
    maxLevel: $('max-level')?.value || '0',
    rarity: $('rarity')?.value ?? '-1'
  });
  if ($('usable-job-only')?.checked) {
    const job = focusedJobId();
    if (job !== null && job !== undefined) query.set('usableJob', String(job));
  }
  try {
    const result = await api('/api/s9a1/items?' + query);
    if (epoch !== searchEpoch) return;
    rememberSearch(searchText);
    page = at; total = result.total;
    const tbody = $('items');
    tbody.replaceChildren();
    for (const item of result.items) {
      const tr = document.createElement('tr');
      const custom = item.kind === 'odd' || item.tag === 'odd' || !!item.mailUnsupportedReason;
      const isEquip = item.kind === 'equipment';
      const maxQty = custom ? 1 : (isEquip ? 20 : 1000000);

      const selTd = document.createElement('td');
      const rowCb = document.createElement('input');
      rowCb.type = 'checkbox';
      rowCb.dataset.rowCheck = String(item.itemId);
      rowCb.disabled = custom;
      rowCb.checked = !custom && selectedTableItems.has(item.itemId);
      selTd.append(rowCb);
      tr.append(selTd);

      const favTd = document.createElement('td');
      const star = document.createElement('span');
      star.setAttribute('role', 'button');
      star.setAttribute('tabindex', '0');
      const fav = isFav(item.itemId);
      star.className = 's9-star' + (fav ? ' on' : '');
      star.dataset.favId = String(item.itemId);
      star.textContent = fav ? '★' : '☆';
      star.title = fav ? '取消收藏' : '加入收藏夹';
      star.onclick = () => {
        toggleFav(item);
        const now = isFav(item.itemId);
        star.classList.toggle('on', now);
        star.textContent = now ? '★' : '☆';
      };
      favTd.append(star);
      tr.append(favTd);

      const idTd = document.createElement('td'); idTd.className = 's9-num'; idTd.textContent = String(item.itemId); tr.append(idTd);
      const nameTd = document.createElement('td');
      nameTd.textContent = item.name;
      if (item.placeholder) {
        const ph = document.createElement('span'); ph.className = 's9-tag-pill'; ph.textContent = '占位'; nameTd.append(' ', ph);
      }
      if (item.customEpic) {
        const ep = document.createElement('span'); ep.className = 's9-tag-pill'; ep.textContent = '自定义史诗'; nameTd.append(' ', ep);
      } else if (item.growthCapable) {
        const ep = document.createElement('span'); ep.className = 's9-tag-pill'; ep.textContent = '可成长'; nameTd.append(' ', ep);
      }
      tr.append(nameTd);

      const lvlTd = document.createElement('td'); lvlTd.className = 's9-num'; lvlTd.textContent = String(item.level); tr.append(lvlTd);

      const rTd = document.createElement('td');
      const rSpan = document.createElement('span');
      rSpan.className = `s9-rarity s9-r-${Math.max(0, Math.min(7, item.rarity || 0))}`;
      rSpan.textContent = rarities[item.rarity] ?? String(item.rarity);
      rTd.append(rSpan); tr.append(rTd);

      const typeTd = document.createElement('td');
      typeTd.textContent = tagText(item.tag) + (item.subType ? ` / ${subText(item.subType)}` : '');
      tr.append(typeTd);

      const stackTd = document.createElement('td');
      stackTd.className = 's9-num';
      stackTd.textContent = isEquip ? '1(多件拆封)' : (item.stackLimit > 0 ? String(item.stackLimit) : '—');
      tr.append(stackTd);

      const quantity = document.createElement('input');
      quantity.type = 'number'; quantity.min = '1';
      quantity.max = String(maxQty);
      quantity.value = String(selectedTableItems.get(item.itemId)?.count || 1);
      quantity.disabled = custom;
      quantity.setAttribute('aria-label', item.name + '数量');
      quantity.onchange = () => {
        const n = Number(quantity.value);
        if (!Number.isSafeInteger(n) || n < 1 || n > maxQty) { quantity.value = '1'; return; }
        if (selectedTableItems.has(item.itemId)) selectedTableItems.get(item.itemId).count = n;
      };
      rowCb.onchange = () => {
        if (rowCb.checked) {
          const n = Math.min(maxQty, Math.max(1, Number(quantity.value) || 1));
          selectedTableItems.set(item.itemId, { itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count: n });
        } else {
          selectedTableItems.delete(item.itemId);
        }
        updateTableBatchBar();
      };
      const qtyTd = document.createElement('td'); qtyTd.append(quantity); tr.append(qtyTd);

      const action = document.createElement('td');
      const wrap = document.createElement('div'); wrap.className = 's9-row-actions';
      const send = document.createElement('button');
      send.type = 'button';
      send.className = 's9-send-btn small';
      send.dataset.templateId = String(item.itemId);
      if (item.customEpic) {
        send.textContent = '定制史诗';
        send.dataset.custom = 'epic';
        send.title = '打开自定义史诗面板，选择 4 个词条与成长等级后发送';
        send.onclick = () => openEpic(item.itemId);
      } else if (item.growthCapable) {
        send.textContent = '成长等级';
        send.dataset.custom = 'growth';
        send.title = '105/110 可成长史诗：设置成长等级后发送';
        send.onclick = () => openEpic(item.itemId);
      } else if (custom) {
        send.textContent = '定制发放';
        send.dataset.custom = 'true';
        send.onclick = () => openWeiyang(item.itemId);
      } else {
        send.textContent = '发邮件';
        send.dataset.custom = 'false';
        send.onclick = () => createGrant(item, Number(quantity.value));
      }
      wrap.append(send);
      if (!custom) {
        const add = document.createElement('button');
        add.type = 'button';
        add.className = 's9-btn-ghost small';
        add.textContent = '+清单';
        add.dataset.action = 'cart';
        add.title = '加入批量待发清单，可与其他物品一起一键并发发放';
        add.onclick = () => addToCart(item, Number(quantity.value));
        wrap.append(add);
      }
      action.append(wrap);
      if (custom) {
        const hint = document.createElement('small');
        hint.className = 's9-item-custom-hint';
        hint.dataset.templateId = String(item.itemId);
        action.append(hint);
      }
      tr.append(action);
      tbody.append(tr);
    }
    if (!result.items.length) {
      const tr = document.createElement('tr'), td = document.createElement('td');
      td.colSpan = 10; td.textContent = '没有匹配物品，请调整名称、ID、分类或筛选条件。';
      tr.append(td); tbody.append(tr);
    }
    const maxPage = Math.max(1, Math.ceil(total / pageSize));
    if ($('total')) $('total').textContent = `共 ${total.toLocaleString()} 项 · 第 ${page + 1} / ${maxPage} 页`;
    if ($('previous')) $('previous').disabled = page === 0;
    if ($('next')) $('next').disabled = (page + 1) * pageSize >= total;
    updateSendButtons();
  } catch (error) { show(error.message, true); }
}

async function createGrant(item, count) {
  if (!canDeliver()) return;
  try {
    if (item.mailUnsupportedReason) throw Error(item.mailUnsupportedReason);
    const isEquip = item.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    if (!Number.isSafeInteger(count) || count < 1 || count > maxQty)
      throw Error(isEquip ? '装备单次数量须为 1–20 件。' : '请输入 1–1,000,000 的有效数量。');
    if (isEquip && item.kind === 'equipment') {
      let epicInfo = null;
      try { epicInfo = await api(`/api/s9a1/epic-options?templateId=${item.itemId}`); } catch (err) { epicInfo = { error: err.message }; }
      if (epicInfo?.error) throw Error(epicInfo.error);
      if (epicInfo?.customEpic || epicInfo?.growthCapable) {
        if (craftEpic && Number(craftEpic.templateId) === Number(item.itemId) && craftEpicValid()) {
          // 高级设置里已加载同模板成长参数，直接按高级参数发送
        } else {
          await openEpic(item.itemId, epicInfo);
          if ($('craft-epic-template')) $('craft-epic-template').value = String(item.itemId);
          show(epicInfo.customEpic
            ? '该装备为自定义史诗：可在“史诗定制”页选择 4 个词条与成长等级后发送，或在高级设置加载参数后回列表发送。'
            : '该装备为可成长史诗：可在“史诗定制”页设置成长等级后发送，或在高级设置加载参数后回列表发送。');
          return;
        }
      }
    }
    const extras = readMailExtras(item);
    if (extras.forge > 0 && item.tag !== 'weapon')
      throw Error('锻造仅支持武器装备，请先将锻造归 0 后再发非武器装备。');
    const batch = GmBatch.createBatch({
      kind: 'mail',
      characters: selectedCharacters(),
      sourceIdentity: state.sourceIdentity,
      templateId: item.itemId,
      count: isEquip ? 1 : count,
      repeat: isEquip ? count : 1,
      name: item.name,
      ...extras
    });
    const extraLine = batch[0].configuration ? `\n附加设置：${batch[0].configuration}` : '';
    const targetCount = selectedCharacters().length;
    if (!fastConfirm(`向 ${targetCount} 个角色发送「${item.name} (#${item.itemId}) × ${count}」（共 ${batch.length} 封邮件）？${extraLine}\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useMailBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

async function createGoldOnlyGrant() {
  if (!canDeliver()) return;
  try {
    const extras = readMailExtras(null);
    if (!Number.isSafeInteger(extras.gold) || extras.gold < 1) throw Error('请在“附带金币”中输入大于 0 的整数金额。');
    const batch = GmBatch.createBatch({
      kind: 'mail',
      goldOnly: true,
      characters: selectedCharacters(),
      sourceIdentity: state.sourceIdentity,
      templateId: 0,
      count: 0,
      ...extras
    });
    if (!fastConfirm(`向 ${batch.length} 个角色各发一封纯金币邮件？\n每封金额：${extras.gold.toLocaleString()} 金币${batch[0].configuration ? '\n' + batch[0].configuration : ''}\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useMailBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

async function createCredit() {
  if (!canDeliver()) return;
  try {
    const amount = Number($('credit-amount').value);
    const batch = GmBatch.createBatch({
      kind: 'credit',
      characters: selectedCharacters(),
      sourceIdentity: GmBatch.sourceFor(state, 'credit'),
      amount
    });
    if (!fastConfirm(`已选 ${selectedIds.size} 个角色，按真实账号去重后批量充值 ${batch.length} 个账号？\n每个账号 ${amount.toLocaleString()} 点券 · 合计 ${(amount * batch.length).toLocaleString()} 点券\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useCreditBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

// ===== 角色资产检视与删邮 =====
function appendCraftAndOptions(cell, item) {
  let any = false;
  if (item.reinforcement > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill craft'; s.textContent = `+${item.reinforcement}`; cell.append(s); any = true;
  }
  if (item.forge > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill craft'; s.textContent = `锻${item.forge}`; cell.append(s); any = true;
  }
  if (item.amplificationType > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill amp';
    s.textContent = `红${ampLabels[item.amplificationType] || item.amplificationType}+${item.amplificationValue}`;
    cell.append(s); any = true;
  }
  if (item.optionSummary) {
    const s = document.createElement('span'); s.className = 's9-tag-pill opt110';
    s.textContent = item.optionSummary;
    cell.append(s); any = true;
  }
  if (!any) cell.textContent = '—';
}

function renderItemRows(tbody, items, isWorn) {
  if (!tbody) return;
  tbody.replaceChildren();
  if (!items || !items.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 6; td.textContent = '空'; tr.append(td); tbody.append(tr); return;
  }
  for (const it of items) {
    const tr = document.createElement('tr');
    const c1 = document.createElement('td');
    c1.textContent = isWorn ? (wornSlots[it.slot] || `部位 #${it.slot}`) : `#${it.slot}`;
    const c2 = document.createElement('td'); c2.className = 's9-num'; c2.textContent = String(it.templateId);
    const c3 = document.createElement('td');
    const r = document.createElement('span'); r.className = `s9-rarity s9-r-${Math.max(0, Math.min(7, it.rarity || 0))}`;
    r.textContent = rarities[it.rarity] ?? '';
    c3.append(r, ' ', it.name || `#${it.templateId}`);
    if (isWorn) {
      const c4 = document.createElement('td'); appendCraftAndOptions(c4, it);
      const c5 = document.createElement('td'); c5.className = 's9-num'; c5.textContent = it.qualityPercent ? `${it.qualityPercent}%` : '—';
      const c6 = document.createElement('td');
      const notes = [];
      if (it.enchantment) notes.push(`附魔#${it.enchantment}`);
      if (it.locked) notes.push('已锁');
      if (it.expiresAt) notes.push(`限:${fmtTime(it.expiresAt)}`);
      c6.textContent = notes.join(' · ') || '正常';
      tr.append(c1, c2, c3, c4, c5, c6);
    } else {
      const c4 = document.createElement('td'); c4.className = 's9-num'; c4.textContent = String(it.count);
      const c5 = document.createElement('td'); appendCraftAndOptions(c5, it);
      const c6 = document.createElement('td'); c6.className = 's9-num';
      const notes = [];
      if (it.qualityPercent) notes.push(`${it.qualityPercent}%`);
      if (it.expiresAt) notes.push(fmtTime(it.expiresAt));
      c6.textContent = notes.join(' · ') || '—';
      tr.append(c1, c2, c3, c4, c5, c6);
    }
    tbody.append(tr);
  }
}

function updateMailDeleteButtons() {
  const ready = canDeliver() && !!currentInspect;
  const count = selectedMailIds.size;
  const safeSelected = currentInspect ? currentInspect.mails.filter(m => selectedMailIds.has(m.mailId) && m.safeDeletable).length : 0;
  if ($('mail-delete-safe')) $('mail-delete-safe').disabled = !ready || count === 0 || safeSelected !== count;
  if ($('mail-delete-force')) $('mail-delete-force').disabled = !ready || count === 0;
  if ($('mail-sel-hint')) $('mail-sel-hint').textContent = count ? `已勾选 ${count} 封（其中可安全删除 ${safeSelected} 封）` : '';
}

// ===== 职业/转职中文目录 =====
function branchNameOf(jobId, branchId) {
  const job = jobCatalog?.find(j => j.id === jobId);
  const b = job?.branches?.find(row => row.id === branchId);
  return b?.name || `分支 ${branchId}`;
}
function focusedJobId() {
  const ch = focusedCharacter();
  const cur = currentInspect && ch && currentInspect.characterId === ch.characterId ? currentInspect : null;
  if (cur) return cur.job;
  return ch ? ch.job : null;
}
async function loadJobCatalog() {
  try {
    const res = await api('/api/s9a1/job-options');
    if (res?.jobs?.length) { jobCatalog = res.jobs; renderJobSelects(); updateJobInfo(); }
  } catch (e) { /* 服务端未就绪时下一次进入页签重试 */ }
}
function renderJobSelects(keepBranch = false) {
  const jobSel = $('maint-job'), branchSel = $('maint-job-branch');
  if (!jobSel || !branchSel) return;
  const prevJob = jobSel.value;
  const prevBranch = keepBranch ? branchSel.value : '';
  jobSel.replaceChildren();
  const keep = document.createElement('option'); keep.value = ''; keep.textContent = '保持当前（不修改基础职业）'; jobSel.append(keep);
  const ids = jobCatalog ? jobCatalog.map(j => j.id) : Object.keys(jobNames).map(Number);
  for (const id of ids) {
    const o = document.createElement('option'); o.value = String(id); o.textContent = `${jobText(id)}（${id}）`; jobSel.append(o);
  }
  if (prevJob && [...jobSel.options].some(o => o.value === prevJob)) jobSel.value = prevJob;
  const targetJob = jobSel.value !== '' ? Number(jobSel.value) : focusedJobId();
  branchSel.replaceChildren();
  const bKeep = document.createElement('option'); bKeep.value = ''; bKeep.textContent = '保持当前'; branchSel.append(bKeep);
  const job = jobCatalog?.find(j => j.id === targetJob);
  if (job?.branches?.length) {
    for (const b of job.branches) {
      const o = document.createElement('option'); o.value = String(b.id);
      o.textContent = `${b.id} · ${b.name}${b.supported ? '' : '（未开放）'}`;
      if (!b.supported) o.disabled = true;
      branchSel.append(o);
    }
  } else if (targetJob !== null) {
    for (let i = 1; i <= 5; i++) { const o = document.createElement('option'); o.value = String(i); o.textContent = `分支 ${i}`; branchSel.append(o); }
  }
  if (prevBranch && [...branchSel.options].some(o => o.value === prevBranch && !o.disabled)) branchSel.value = prevBranch;
}
function updateJobInfo() {
  const el = $('maint-job-info'); if (!el) return;
  const ch = focusedCharacter();
  if (!ch) { el.textContent = '当前职业：请先在左侧点选一个角色'; return; }
  const cur = currentInspect && currentInspect.characterId === ch.characterId ? currentInspect : null;
  if (cur) {
    const branch = cur.growType & 15, stage = cur.growType >> 4;
    el.textContent = `当前：${jobText(cur.job)} · ${branchNameOf(cur.job, branch)}（分支 ${branch}）· ${awakenStageNames[stage] ?? '觉醒阶段 ' + stage}（${stage}）· Lv.${cur.level} · 名望 ${Number(cur.fame || 0).toLocaleString()}`;
  } else {
    el.textContent = `当前：${jobText(ch.job)}（正在读取分支与觉醒阶段…）`;
  }
}

function renderInspect(data) {
  currentInspect = data;
  selectedMailIds.clear();
  if ($('inspect-empty')) $('inspect-empty').hidden = true;
  if ($('inspect-body')) $('inspect-body').hidden = false;

  const metrics = $('inspect-metrics');
  if (metrics) {
    metrics.replaceChildren();
    const cards = [
      ['角色 / 账号', `${data.name} (#${data.characterId}) · ${data.account}`],
      ['职业 / 等级', `${jobText(data.job)} · 分支 ${data.growType & 15} · 觉醒 ${data.growType >> 4} · Lv.${data.level}`],
      ['冒险家名望', Number(data.fame ?? 0).toLocaleString()],
      ['状态 / 场景', data.online ? `在线 · ${data.scene}` : '离线'],
      ['点券 (Cera)', Number(data.cera || 0).toLocaleString()],
      ['背包金币', Number(data.gold || 0).toLocaleString()],
      ['账号金库金币', Number(data.accountCargoGold || 0).toLocaleString()],
      ['复活币', Number(data.coin || 0).toLocaleString()],
      ['疲劳值', `${data.fatigue} / ${data.fatigueLimit}`, data.fatigueLimit > 0 ? Math.min(100, Math.round(data.fatigue * 100 / data.fatigueLimit)) : 0],
      ['SP / TP', `${data.sp ?? 0} / ${data.tp ?? 0}`]
    ];
    for (const [k, v, pct] of cards) {
      const div = document.createElement('div'); div.className = 's9-metric';
      const sm = document.createElement('small'); sm.textContent = k;
      const st = document.createElement('strong'); st.textContent = v;
      div.append(sm, st);
      if (pct !== undefined) {
        const bar = document.createElement('div'); bar.className = 's9-bar';
        const inner = document.createElement('i'); if (inner.style) inner.style.width = `${pct}%`;
        bar.append(inner); div.append(bar);
      }
      metrics.append(div);
    }
  }
  if ($('maint-fatigue-info')) $('maint-fatigue-info').textContent = `当前疲劳：${data.fatigue} / ${data.fatigueLimit}（${data.name}）`;
  if ($('maint-skill-info')) $('maint-skill-info').textContent = `当前 SP：${data.sp ?? 0} · TP：${data.tp ?? 0}（${data.name}）`;
  if ($('maint-level-info')) $('maint-level-info').textContent = `当前等级：Lv.${data.level}（${data.name}${data.level >= 110 ? ' · 已满级' : ''}）`;
  updateJobInfo();

  const fameTotal = $('inspect-fame-total'), fameList = $('inspect-fame-list');
  if (fameTotal) fameTotal.textContent = `合计 ${Number(data.fame ?? 0).toLocaleString()}`;
  if (fameList) {
    fameList.replaceChildren();
    const rows = Array.isArray(data.fameBreakdown) ? data.fameBreakdown : [];
    if (!rows.length) {
      const empty = document.createElement('div'); empty.className = 'hint'; empty.textContent = '暂无明细数据';
      fameList.append(empty);
    } else {
      let group = null, groupSum = 0, groupBox = null;
      const flushGroup = () => {
        if (groupBox && group) {
          const head = document.createElement('div'); head.className = 's9-fame-group';
          head.textContent = `${group} · 小计 ${groupSum.toLocaleString()}`;
          groupBox.prepend(head);
        }
      };
      for (const row of rows) {
        const cat = row.category || '其他';
        if (cat !== group) {
          flushGroup();
          group = cat; groupSum = 0;
          groupBox = document.createElement('div'); groupBox.className = 's9-fame-group-box';
          fameList.append(groupBox);
        }
        groupSum += Number(row.value || 0);
        const line = document.createElement('div');
        line.className = 's9-fame-row' + (Number(row.value || 0) === 0 ? ' zero' : '');
        const label = document.createElement('span'); label.textContent = row.label || cat;
        const val = document.createElement('span'); val.textContent = `${Number(row.value || 0) >= 0 ? '+' : ''}${Number(row.value || 0).toLocaleString()}`;
        line.append(label, val);
        groupBox.append(line);
      }
      flushGroup();
    }
  }

  const contracts = $('inspect-contracts');
  if (contracts) {
    contracts.replaceChildren();
    const cList = [
      ['霸王之契约 (22)', data.conquerorExpiresAt],
      ['达人之契约 (27)', data.skillMasterExpiresAt],
      ['晶之契约 (97)', data.crystalExpiresAt],
      ['成长之契约 (84)', data.growthExpiresAt]
    ];
    for (const [label, exp] of cList) {
      const info = fmtContract(exp);
      const chip = document.createElement('div');
      chip.className = 's9-contract-chip' + (info.active ? ' active' : '');
      const st = document.createElement('strong'); st.textContent = label;
      const tx = document.createElement('span'); tx.textContent = info.text;
      chip.append(st, tx);
      contracts.append(chip);
    }
  }

  if ($('cnt-worn')) $('cnt-worn').textContent = String((data.worn || []).length);
  if ($('cnt-bag')) $('cnt-bag').textContent = String((data.bagItems || []).length);
  if ($('cnt-cargo')) $('cnt-cargo').textContent = String((data.cargoItems || []).length);
  if ($('cnt-mails')) $('cnt-mails').textContent = `${data.visibleMailCount} / 未读 ${data.unreadMailCount}`;

  renderItemRows($('tbody-worn'), data.worn, true);
  renderItemRows($('tbody-bag'), data.bagItems, false);
  renderItemRows($('tbody-cargo'), data.cargoItems, false);

  const mBody = $('tbody-mails');
  if (mBody) {
    mBody.replaceChildren();
    if (!data.mails || !data.mails.length) {
      const tr = document.createElement('tr'), td = document.createElement('td');
      td.colSpan = 6; td.textContent = '邮箱为空'; tr.append(td); mBody.append(tr);
    } else {
      for (const mail of data.mails) {
        const tr = document.createElement('tr');
        const tdSel = document.createElement('td');
        const cb = document.createElement('input');
        cb.type = 'checkbox';
        cb.dataset.mailId = mail.mailId;
        cb.onchange = () => {
          if (cb.checked) selectedMailIds.add(mail.mailId);
          else selectedMailIds.delete(mail.mailId);
          updateMailDeleteButtons();
        };
        tdSel.append(cb);

        const tdId = document.createElement('td'); tdId.className = 's9-num'; tdId.textContent = mail.mailId;
        const tdTitle = document.createElement('td');
        const strong = document.createElement('strong'); strong.textContent = mail.title || '(无标题)';
        const sub = document.createElement('small');
        if (sub.style) { sub.style.display = 'block'; sub.style.color = '#64748b'; }
        sub.textContent = `发件人：${mail.sender || '系统'}${mail.body ? ' · ' + mail.body.slice(0, 60) : ''}`;
        tdTitle.append(strong, sub);

        const tdGold = document.createElement('td'); tdGold.className = 's9-num';
        tdGold.textContent = mail.gold > 0 ? `${mail.gold.toLocaleString()}${mail.goldClaimed ? ' (已领)' : ''}` : '—';

        const tdAtt = document.createElement('td');
        if (!mail.attachments || !mail.attachments.length) {
          tdAtt.textContent = '无附件';
        } else {
          for (const a of mail.attachments) {
            const line = document.createElement('div');
            line.textContent = `${a.name || '#' + a.templateId} ×${a.count}` +
              (a.reinforcement ? ` +${a.reinforcement}` : '') +
              (a.forge ? ` 锻${a.forge}` : '') +
              (a.claimed ? ' [已领]' : a.expired ? ' [已过期]' : ' [未领]');
            tdAtt.append(line);
          }
        }

        const tdStat = document.createElement('td');
        const tag = document.createElement('span');
        tag.className = 's9-tag-pill ' + (mail.safeDeletable ? 'ok' : 'danger');
        tag.textContent = mail.safeDeletable ? '可安全删除' : '含未领附件/金币';
        const time = document.createElement('small');
        if (time.style) { time.style.display = 'block'; time.style.color = '#64748b'; }
        time.textContent = fmtTime(mail.created) + (mail.read ? ' · 已读' : ' · 未读');
        tdStat.append(tag, time);

        tr.append(tdSel, tdId, tdTitle, tdGold, tdAtt, tdStat);
        mBody.append(tr);
      }
    }
  }
  updateMailDeleteButtons();
}

async function loadInspect(characterId) {
  if (!state?.serverRunning) { show('游戏服务端尚未就绪，暂无法读取角色资产。', true); return; }
  try {
    const data = await api(`/api/s9a1/characters/${characterId}/inspect`);
    renderInspect(data);
  } catch (error) {
    show(error.message, true);
  }
}

// ===== 单角色运维 =====
async function runMaintenance(payload, confirmText) {
  if (!canDeliver()) return;
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  if (!confirm(confirmText)) return;
  busy = true;
  updateSendButtons();
  try {
    const req = {
      characterId: ch.characterId,
      requestId: GmBatch.randomUuid(),
      sourceIdentity: GmBatch.sourceFor(state, 'credit'),
      reason: ($('maint-reason')?.value || '').trim() || undefined,
      ...payload
    };
    const res = await api('/api/s9a1/maintenance', req);
    show(`运维执行成功（${res.status}）：${res.result?.summary || '已完成并回读'}`);
    await loadInspect(ch.characterId);
  } catch (error) {
    show(error.message, true);
  } finally {
    busy = false;
    updateSendButtons();
  }
}

// ===== 在线与公告 =====
function renderOnlineTable() {
  const tbody = $('tbody-online');
  const sel = $('notice-target');
  if (!tbody || !sel) return;
  tbody.replaceChildren();
  const prevTarget = sel.value;
  sel.replaceChildren();
  const allOpt = document.createElement('option'); allOpt.value = '0'; allOpt.textContent = `全服所有在线玩家 (${onlinePlayers.length} 人)`; sel.append(allOpt);

  if ($('online-summary')) $('online-summary').textContent = `当前实时在线 ${onlinePlayers.length} 人`;
  if (!onlinePlayers.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 8; td.textContent = state?.serverRunning ? '当前没有在线角色。' : '游戏服务端尚未就绪。';
    tr.append(td); tbody.append(tr);
    return;
  }
  for (const p of onlinePlayers) {
    const opt = document.createElement('option');
    opt.value = String(p.characterId);
    opt.textContent = `${p.name} (#${p.characterId} · ${p.account} · ${p.scene})`;
    sel.append(opt);

    const tr = document.createElement('tr');
    const cols = [String(p.characterId), p.name, p.account, String(p.level), jobText(p.job), `#${p.channelId} (${p.channelKind})`, p.scene];
    cols.forEach((v, i) => {
      const td = document.createElement('td');
      if (i === 0 || i === 3) td.className = 's9-num';
      td.textContent = v;
      tr.append(td);
    });
    const act = document.createElement('td');
    const row = document.createElement('div'); row.className = 's9-btn-row';
    const bInspect = document.createElement('button'); bInspect.type = 'button'; bInspect.className = 'small'; bInspect.textContent = '检视';
    bInspect.onclick = () => { setFocusedCharacter(p.characterId, false); switchPane('pane-inspect'); };
    const bMsg = document.createElement('button'); bMsg.type = 'button'; bMsg.className = 'small'; bMsg.textContent = '私发公告';
    bMsg.onclick = () => { $('notice-target').value = String(p.characterId); $('notice-text')?.focus?.(); };
    const bKick = document.createElement('button'); bKick.type = 'button'; bKick.className = 'small s9-btn-danger'; bKick.textContent = '踢下线';
    bKick.onclick = async () => {
      if (!confirm(`确定安全断开在线角色「${p.name}」(#${p.characterId} · ${p.account}) 的连接？`)) return;
      try {
        const res = await api('/api/s9a1/kick', { characterId: p.characterId, account: p.account });
        show(res.message || `已断开 ${p.name}`);
        await loadOnline();
      } catch (e) { show(e.message, true); }
    };
    row.append(bInspect, bMsg, bKick);
    act.append(row);
    tr.append(act);
    tbody.append(tr);
  }
  if (sel.options && [...sel.options].some(o => o.value === prevTarget)) sel.value = prevTarget;
}

async function loadOnline() {
  if (!state?.serverRunning) {
    onlinePlayers = []; onlineMap = new Map();
    if ($('online-pill')) { $('online-pill').textContent = '在线 — 人'; $('online-pill').classList.toggle('online', false); }
    if ($('tab-online-badge')) $('tab-online-badge').textContent = '0';
    patchOnlineBadgesInPlace();
    if (activePane === 'pane-online') renderOnlineTable();
    return;
  }
  const prevKeys = [...onlineMap.keys()].sort((a,b) => a - b).join(',');
  const data = await api('/api/s9a1/online');
  onlinePlayers = Array.isArray(data?.players) ? data.players : [];
  onlineMap = new Map(onlinePlayers.map(p => [p.characterId, p]));
  if ($('online-pill')) {
    $('online-pill').textContent = `在线 ${onlinePlayers.length} 人`;
    $('online-pill').classList.toggle('online', onlinePlayers.length > 0);
  }
  if ($('tab-online-badge')) $('tab-online-badge').textContent = String(onlinePlayers.length);
  const nextKeys = [...onlineMap.keys()].sort((a,b) => a - b).join(',');
  if ($('filter-online-only')?.checked && prevKeys !== nextKeys) renderCharacters(true);
  else patchOnlineBadgesInPlace();
  if (activePane === 'pane-online') renderOnlineTable();
}

// ===== 服务端审计 =====
async function loadAudit(at = 0) {
  const pageSize = 30;
  const query = new URLSearchParams({
    account: ($('audit-account')?.value || '').trim(),
    action: $('audit-action')?.value || '',
    q: ($('audit-q')?.value || '').trim(),
    offset: String(at * pageSize),
    limit: String(pageSize)
  });
  const data = await api('/api/s9a1/audit?' + query);
  auditPage = at; auditTotal = data.total || 0;
  const tbody = $('tbody-audit');
  if (!tbody) return;
  tbody.replaceChildren();
  const entries = Array.isArray(data.entries) ? data.entries : [];
  if (!entries.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 7; td.textContent = '暂无匹配的审计记录。'; tr.append(td); tbody.append(tr);
  } else {
    for (const e of entries) {
      const tr = document.createElement('tr');
      const t = new Date(e.timeUtc).toLocaleString('zh-CN', { hour12: false });
      const vals = [t, e.action, e.status, e.account || '—', e.characterName || (e.characterId ? `#${e.characterId}` : '—'), e.summary || '—', e.detail || '—'];
      vals.forEach((v, i) => {
        const td = document.createElement('td');
        if (i === 0) td.className = 's9-num';
        td.textContent = v;
        tr.append(td);
      });
      tbody.append(tr);
    }
  }
  const maxPage = Math.max(1, Math.ceil(auditTotal / pageSize));
  if ($('audit-total')) $('audit-total').textContent = `共 ${auditTotal.toLocaleString()} 条 · 第 ${auditPage + 1} / ${maxPage} 页`;
  if ($('audit-prev')) $('audit-prev').disabled = auditPage === 0;
  if ($('audit-next')) $('audit-next').disabled = (auditPage + 1) * pageSize >= auditTotal;
}

async function exportAuditCsv() {
  if (typeof URL === 'undefined' || !document.body) return;
  try {
    const query = new URLSearchParams({
      account: ($('audit-account')?.value || '').trim(),
      action: $('audit-action')?.value || '',
      q: ($('audit-q')?.value || '').trim()
    });
    const resp = await fetch('/api/s9a1/audit/csv?' + query, { credentials: 'same-origin', cache: 'no-store' });
    if (!resp.ok) throw Error(`导出失败 (${resp.status})`);
    const blob = await resp.blob();
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `gm-audit-${new Date().toISOString().slice(0,19).replace(/[:T]/g,'-')}.csv`;
    document.body.append(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 5000);
  } catch (e) { show(e.message, true); }
}

// ===== 批量执行与本地回执 =====
function targetPreview(batch) { return batch.slice(0,8).map(row => row.target).join('\n') + (batch.length > 8 ? `\n…另 ${batch.length - 8} 个目标` : ''); }
function progressText(value) {
  return `已处理 ${value.completed} / ${value.total} · 已确认 ${value.confirmed} · 排队 ${value.queued} · 待核对 ${value.unknown} · 拒绝 ${value.rejected} · 待提交 ${value.prepared}`;
}

async function runBatch(batch, opts = {}) {
  if (!canDeliver()) return;
  if (batch.some(record => !GmBatch.belongs(record, state))) throw Error('此请求属于另一套服务端资源；请返回原数据源核对。');
  busy = true;
  updateSendButtons(); renderRecords();
  if ($('batch-progress')) $('batch-progress').hidden = false;
  const useMailBatch = opts.useMailBatch === true && batch.every(row => GmBatch.kindOf(row) === 'mail');
  const useCreditBatch = opts.useCreditBatch === true && batch.every(row => GmBatch.kindOf(row) === 'credit');
  try {
    const result = await GmBatch.sendBatch(batch, {
      storage: localStorage,
      send: (path, request) => {
        if (request.sourceIdentity !== GmBatch.sourceFor(state, path === '/api/s9a1/credit' ? 'credit' : 'mail'))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api(path, request);
      },
      sendMailBatch: useMailBatch ? requests => {
        if (requests.some(request => request.sourceIdentity !== state?.sourceIdentity))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api('/api/s9a1/grant-batch', { requests });
      } : undefined,
      sendCreditBatch: useCreditBatch ? requests => {
        if (requests.some(request => request.sourceIdentity !== state?.creditSourceIdentity))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api('/api/s9a1/credit-batch', { requests });
      } : undefined,
      onProgress: value => { if ($('batch-progress')) $('batch-progress').textContent = progressText(value); renderRecords(); }
    });
    show(progressText(result) +
      (result.queued ? '\n其中部分账号正在刷图/换线中，已自动入队等待服务端安全投递（不影响继续发新物品或点券）。' : '') +
      (result.unknown ? '\n存在结果不明条目，可在“回执与审计”按需核对或清理。' : ''),
      !!(result.unknown || result.rejected));
  } catch (error) {
    show(error.message + '\n本批已停止，可在“回执与审计”查看或重试。', true);
  } finally {
    busy = false;
    renderRecords();
    updateSendButtons();
  }
}

function retryBatch(batch) {
  if (!canDeliver()) return;
  if (!fastConfirm(`使用原始参数核对 / 重试 ${batch.length} 个请求？\n${targetPreview(batch)}\n保留原请求编号；已成功的请求不会重复发放。`)) return;
  const canMailBatch = batch.length >= 2 && batch.every(r => GmBatch.kindOf(r) === 'mail' && !r.request?.weiyang);
  const canCreditBatch = batch.length >= 2 && batch.every(r => GmBatch.kindOf(r) === 'credit');
  runBatch(batch, { useMailBatch: canMailBatch, useCreditBatch: canCreditBatch }).catch(error => show(error.message, true));
}

function receiptText(record) {
  if (record.status === 'confirmed') return GmBatch.kindOf(record) === 'credit' ? `已到账并回读 · 当前点券 ${record.result?.currentCera ?? '—'}` : `邮件已保存并回读 · 邮件 #${record.result?.messageId ?? '—'}`;
  if (record.status === 'queued') return '请求已保存，等待发放或核对回执';
  if (record.status === 'rejected') return '服务端拒绝 · 未发放';
  if (record.status === 'prepared') return '已保存 · 待提交';
  return '结果不明 · 待核对原请求';
}

function renderRecords() {
  const panel = $('requests');
  if (!panel) return;
  panel.replaceChildren();
  let rows;
  try { rows = records().filter(row => GmBatch.belongs(row, state)); }
  catch (error) { panel.textContent = error.message; return; }
  const pendingCount = rows.filter(GmBatch.pending).length;
  const badge = $('tab-pending-badge');
  if (badge) {
    badge.hidden = pendingCount === 0;
    badge.textContent = String(pendingCount);
  }

  const hideDone = !!$('records-hide-done')?.checked;
  const groups = new Map();
  for (const row of rows) {
    const key = row.batchId || row.request.requestId;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(row);
  }
  let shown = 0;
  for (const batch of [...groups.values()].reverse()) {
    const retryable = batch.filter(GmBatch.pending);
    if (hideDone && !retryable.length) continue;
    shown++;
    const first = batch[0], summary = GmBatch.summarize(batch, batch.filter(row => row.status !== 'prepared').length);
    const box = document.createElement('article'); box.className = 's9-batch';
    const head = document.createElement('div'); head.className = 's9-batch-header';
    const title = document.createElement('strong');
    const distinctTemplates = new Set(batch.map(r => r.request.templateId));
    title.textContent = GmBatch.kindOf(first) === 'credit'
      ? `点券充值 · ${first.request.amount.toLocaleString()} / 账号 · ${batch.length} 个账号`
      : distinctTemplates.size > 1
        ? `清单批量发物 · ${distinctTemplates.size} 种物品 · 共 ${batch.length} 封邮件`
        : first.request.templateId === 0
          ? `${first.name} · ${batch.length} 个角色`
          : `${first.name} (#${first.request.templateId}) × ${first.request.count} · ${batch.length} 个角色`;
    head.append(title);
    const actions = document.createElement('div'); actions.className = 's9-batch-actions';
    if (retryable.length) {
      const retry = document.createElement('button'); retry.type = 'button'; retry.className = 'small'; retry.textContent = `核对 / 重试 ${retryable.length} 条`;
      retry.disabled = !canDeliver(); retry.onclick = () => retryBatch(retryable); actions.append(retry);
    }
    const delBatch = document.createElement('button'); delBatch.type = 'button'; delBatch.className = 's9-btn-ghost small'; delBatch.textContent = '移除记录';
    delBatch.onclick = () => {
      const ids = new Set(batch.map(r => r.request.requestId));
      GmBatch.removeRecords(localStorage, r => ids.has(r.request.requestId));
      renderRecords();
    };
    actions.append(delBatch);
    head.append(actions);
    const status = document.createElement('p'); status.className = 'hint'; status.textContent = progressText(summary);
    const details = document.createElement('details'); details.open = retryable.length > 0 && batch.length <= 12;
    const toggle = document.createElement('summary'); toggle.textContent = `${batch.length} 条目标明细 · ${new Date(first.created).toLocaleString('zh-CN', { hour12: false })}`;
    details.append(toggle);
    if (first.configuration) {
      const cfg = document.createElement('p'); cfg.className = 's9-configuration'; cfg.textContent = first.configuration; details.append(cfg);
    }
    for (const row of batch) {
      const item = document.createElement('div'); item.className = 's9-record';
      const target = document.createElement('p'); target.textContent = `${row.target} · ${row.name} · ${receiptText(row)}`;
      const meta = document.createElement('small'); meta.textContent = `请求号：${row.request.requestId}`;
      item.append(target, meta);
      if (row.error) { const err = document.createElement('p'); err.className = 'error'; err.textContent = row.error; item.append(err); }
      if (GmBatch.pending(row)) {
        const one = document.createElement('button'); one.type = 'button'; one.className = 'small'; one.textContent = '重试此条';
        one.disabled = !canDeliver(); one.onclick = () => retryBatch([row]); item.append(one);
      }
      details.append(item);
    }
    box.append(head, status, details);
    panel.append(box);
  }
  if (!shown) {
    const empty = document.createElement('p'); empty.className = 'hint';
    empty.textContent = hideDone ? '没有待处理或未完成的本地批次。' : '当前数据源尚无本地批量发放记录。';
    panel.append(empty);
  }
}

// ===== 全量刷新 vs 轻轮询（不打断滚动和输入）=====
function applyStatusHeaders(next) {
  const clientVer = next.clientVersion === '110' ? '110' : '100';
  if (document.title !== undefined) document.title = `DNF${clientVer} · GM 运营工作台`;
  if ($('brand-version')) $('brand-version').textContent = clientVer;
  if ($('version-tag')) $('version-tag').textContent = clientVer === '110' ? '110CN 在线 + 离线运维' : 'S9A1 在线 + 离线运维';
  const conn = $('connection');
  if (conn) {
    conn.textContent = next.serverRunning
      ? (clientVer === '110' ? '110CN 服务端运行中' : 'S9A1 服务端运行中')
      : (clientVer === '110' ? '110CN 服务端尚未就绪' : 'S9A1 服务端尚未就绪');
    conn.className = 's9-conn ' + (next.serverRunning ? 'ok' : 'err');
  }
  if ($('database')) $('database').textContent = next.databaseId || '—';
  if ($('pvf')) $('pvf').textContent = next.pvf || '—';
  const catText = next.catalogError ? '索引加载失败：' + next.catalogError : next.ready ? `物品索引已就绪 · ${next.loaded.toLocaleString()} 项` : `正在建立物品索引 · 已加载 ${next.loaded.toLocaleString()} 项`;
  if ($('catalog-state')) $('catalog-state').textContent = catText;
  if ($('catalog-pill')) $('catalog-pill').textContent = next.ready ? `索引 ${next.loaded.toLocaleString()} 项` : '索引加载中…';
}

async function refreshFull() {
  clearTimeout(poll);
  try {
    const next = await api('/api/s9a1/status');
    const becameReady = next.ready && !state?.ready;
    const prevSource = state?.sourceIdentity;
    state = next;
    applyStatusHeaders(state);
    const [data] = await Promise.all([
      api('/api/s9a1/characters'),
      loadWeiyangCatalog(),
      loadJobCatalog().catch(() => {}),
      loadQuestChapters(),
      loadOnline().catch(() => {})
    ]);
    state.directoryStatus = data.status;
    if (selectionIdentity !== state.sourceIdentity) {
      selectedIds.clear();
      focusedCharId = 0;
      categoriesLoaded = false;
    }
    selectionIdentity = state.sourceIdentity;
    directory = data.characters || [];
    selectedIds = new Set([...selectedIds].filter(id => directory.some(row => row.characterId === id)));
    if (focusedCharId && !directory.some(row => row.characterId === focusedCharId)) focusedCharId = 0;
    renderCharacters(true);
    renderRecords();
    if (state.ready && (!categoriesLoaded || prevSource !== state.sourceIdentity)) await loadCategories();
    if (becameReady) await search(0);
    updateSendButtons();
  } catch (error) {
    if (state) state.directoryStatus = 'Unavailable';
    if ($('connection')) { $('connection').textContent = '适配器连接失败'; $('connection').className = 's9-conn err'; }
    show(error.message, true);
    updateSendButtons();
  } finally {
    poll = setTimeout(pollLive, state?.ready || state?.catalogError ? 10000 : 2500);
  }
}

async function pollLive() {
  clearTimeout(poll);
  try {
    const next = await api('/api/s9a1/status');
    const sourceChanged = !state || next.sourceIdentity !== state.sourceIdentity;
    const becameReady = next.ready && !state?.ready;
    if (sourceChanged || becameReady) {
      await refreshFull();
      return;
    }
    next.directoryStatus = state.directoryStatus;
    state = next;
    applyStatusHeaders(state);
    await loadOnline().catch(() => {});
    updateSendButtons();
  } catch {
    if ($('connection')) { $('connection').textContent = '适配器连接中断'; $('connection').className = 's9-conn err'; }
  } finally {
    poll = setTimeout(pollLive, state?.ready || state?.catalogError ? 10000 : 2500);
  }
}

// ===== 事件绑定（兼容原生浏览器与轻量级 Node DOM 沙箱）=====
document.querySelectorAll('.s9-tab').forEach(btn => {
  if (btn.dataset?.pane) btn.onclick = () => switchPane(btn.dataset.pane);
});
document.querySelectorAll('.s9-subtab').forEach(btn => {
  if (btn.dataset?.sub) btn.onclick = () => switchSubPane(btn.dataset.sub);
});

if ($('online-pill')) $('online-pill').onclick = () => switchPane('pane-online');
if ($('cart-pill')) $('cart-pill').onclick = () => {
  switchPane('pane-items');
  if (batchCart.length) $('cart-panel')?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  else show('当前待发清单为空；请在物品表右侧点击「+清单」添加多种物品。');
};
if ($('focus-goto-inspect')) $('focus-goto-inspect').onclick = () => switchPane('pane-inspect');
if ($('focus-goto-maint')) $('focus-goto-maint').onclick = () => switchPane('pane-wallet');

if ($('refresh')) $('refresh').onclick = refreshFull;
if ($('character-filter')) $('character-filter').oninput = () => renderCharacters(false);
if ($('filter-online-only')) $('filter-online-only').onchange = () => renderCharacters(false);
if ($('select-visible')) $('select-visible').onclick = () => {
  if (!canSelectCharacters()) return;
  for (const row of visibleCharacters()) selectedIds.add(row.characterId);
  renderCharacters(true);
  show(`已全选当前筛选的 ${selectedIds.size} 个角色（自动按批并发发送）。`);
};
if ($('clear-selection')) $('clear-selection').onclick = () => { if (!busy) { selectedIds.clear(); renderCharacters(true); } };

// 物品表多选与快速批量粘贴
if ($('items-check-all')) $('items-check-all').onchange = () => {
  const checked = $('items-check-all').checked;
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => {
    if (cb.disabled) return;
    if (cb.checked !== checked) {
      cb.checked = checked;
      cb.onchange?.();
    }
  });
  updateTableBatchBar();
};
if ($('table-clear-selected')) $('table-clear-selected').onclick = () => {
  selectedTableItems.clear();
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
  updateTableBatchBar();
};
if ($('table-cart-selected')) $('table-cart-selected').onclick = () => {
  const entries = [...selectedTableItems.values()];
  if (!entries.length) return;
  for (const e of entries) addToCart(e, e.count, true);
  renderCart();
  selectedTableItems.clear();
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
  updateTableBatchBar();
  show(`已将选中的 ${entries.length} 种物品全部加入待发清单。`);
};
if ($('table-send-selected')) $('table-send-selected').onclick = async () => {
  const entries = [...selectedTableItems.values()];
  if (!entries.length) return;
  try {
    const sent = await sendItemsBatch(entries, '多选批量发物');
    if (sent) {
      selectedTableItems.clear();
      $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
      updateTableBatchBar();
    }
  } catch (error) { show(error.message, true); }
};
if ($('paste-send-now')) $('paste-send-now').onclick = () => resolveAndRunPaste(true);
if ($('paste-add-cart')) $('paste-add-cart').onclick = () => resolveAndRunPaste(false);
if ($('paste-clear')) $('paste-clear').onclick = () => {
  if ($('paste-items-input')) $('paste-items-input').value = '';
  if ($('paste-status')) $('paste-status').textContent = '';
};

// 物品筛选与搜索
if ($('search-form')) $('search-form').onsubmit = e => { e.preventDefault(); search(0); };
['rarity','sort-by','page-size','real-only','usable-job-only'].forEach(id => {
  if ($(id)) $(id).onchange = () => { if (state?.ready) search(0); };
});
if ($('cat-reset')) $('cat-reset').onclick = () => selectCategory('', '', '');
if ($('previous')) $('previous').onclick = () => search(Math.max(0, page - 1));
if ($('next')) $('next').onclick = () => search(page + 1);

// 批量待发购物车
if ($('cart-send')) $('cart-send').onclick = sendCartBatch;
if ($('cart-clear')) $('cart-clear').onclick = () => { batchCart = []; renderCart(); };

// 一键发送毕业装备（C 装/奶装按职业自动区分；全部附魔/增幅/贴膜/徽章一次完成）
if ($('graduation-send')) $('graduation-send').onclick = async () => {
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点选一个角色。', true); return; }
  if (!canDeliver()) return;
  const style = $('graduation-style')?.value || 'auto';
  const damageType = $('graduation-damage')?.value || 'auto';
  const styleAsk = style === 'dps' ? '强制 C 装（攻速直伤）' : style === 'support' ? '强制 奶装（辅助）' : '按职业自动识别 C 装/奶装';
  const dmgAsk = damageType === 'phys' ? '物理攻击力（主属性力量 / 增幅力量）' : damageType === 'magic' ? '魔法攻击力（主属性智力 / 增幅智力）' : damageType === 'indep' ? '独立攻击力（沿用较高四维）' : '自动（按四维判定物理/魔法）';
  if (!fastConfirm(`确定为角色「${ch.name}」(#${ch.characterId}) 一键发送整套毕业装备？\n类型：${styleAsk}\n输出属性：${dmgAsk}（奶装固定移速/自身主属性）\n共 45 件：12 件毕业装备（自定义史诗毕业词条+成长40、附魔/增幅/武器锻8/贴膜/玲珑+输出白金徽章）+ 12 件毕业增益换装（3 个技能等级宝珠 + 2 个 Buff 白金徽章）+ 1 枚史诗满属性辟邪玉 + 20 件特色毕业（24 年至尊称号带宝珠、23 年奶/换装称号带 +2 宝珠、海岸椰影[增益强化]、24 年至尊宠物+23 年奶尊宠物均附魔、24 年宠物装备 3 件、23 年国庆光环、稀有克隆武器装扮[80级]、稀有克隆皮肤装扮[80级]、23 年夏日纹章、神兽神器装扮 8 件套镶嵌徽章）。\n同时自动解锁三槽并补满收集箱/护石符文/仓库。\n以 45 封邮件发送，领取后穿戴即可。`)) return;
  busy = true;
  updateSendButtons();
  if ($('batch-progress')) { $('batch-progress').hidden = false; $('batch-progress').textContent = '正在生成并发送整套毕业装备与换装…'; }
  try {
    const res = await api('/api/s9a1/graduation', { characterId: ch.characterId, style, damageType });
    const failed = (res.results || []).filter(r => !r.success);
    const summary = `已发送 ${res.sent}/${res.total} 件（毕业装备 ${res.mainTotal} + 换装 ${res.buffTotal} + 辟邪玉 1 + 特色 ${res.extrasTotal || 0}） · ${res.styleLabel} · 武器：${res.weapon} · 防具：${res.armorType} · 白金：[${res.platinum || ''}] · 换装：[${res.buffSkill || ''}] · ${res.weiyang || ''}${res.slotUnlock ? ' · ' + res.slotUnlock : ''}${(res.autoNotes && res.autoNotes.length) ? ' · ' + res.autoNotes.join('；') : ''}`;
    if ($('graduation-result')) $('graduation-result').textContent = summary;
    show(`毕业装备发放完成：${summary}` + (failed.length ? `\n失败 ${failed.length} 件：` + failed.map(f => `${f.slot || ''}${f.name || f.templateId || ''}：${f.error}`).join('；') : ''), failed.length > 0);
    await loadInspect(ch.characterId);
  } catch (error) {
    if ($('graduation-result')) $('graduation-result').textContent = '发放失败：' + error.message;
    show(error.message, true);
  } finally {
    busy = false;
    if ($('batch-progress')) $('batch-progress').hidden = true;
    updateSendButtons();
  }
};

// 高级邮件与打造
['mail-sender','mail-title','mail-body','mail-gold','craft-quality','craft-reinforce','craft-forge','craft-amp-type','craft-amp-val']
  .forEach(id => {
    const el = $(id);
    if (el) { el.oninput = updateAdvancedSummary; el.onchange = updateAdvancedSummary; }
  });
document.querySelectorAll('[data-gold-preset]').forEach(btn => {
  if (btn.dataset?.goldPreset) btn.onclick = () => { $('mail-gold').value = btn.dataset.goldPreset; updateAdvancedSummary(); };
});
if ($('craft-preset-top')) $('craft-preset-top').onclick = () => { $('craft-quality').value = '100'; updateAdvancedSummary(); };
if ($('craft-preset-12')) $('craft-preset-12').onclick = () => { $('craft-quality').value = '100'; $('craft-reinforce').value = '12'; updateAdvancedSummary(); };
if ($('craft-preset-12-8')) $('craft-preset-12-8').onclick = () => { $('craft-quality').value = '100'; $('craft-reinforce').value = '12'; $('craft-forge').value = '8'; updateAdvancedSummary(); };
// 高级设置：自定义史诗参数
if ($('craft-epic-load')) $('craft-epic-load').onclick = () => { loadCraftEpic(); };
if ($('craft-epic-template')) $('craft-epic-template').onkeydown = e => {
  if (e.key === 'Enter') { e.preventDefault(); loadCraftEpic(); }
};
for (const id of ['craft-epic-opt-1', 'craft-epic-opt-2', 'craft-epic-opt-3', 'craft-epic-opt-4', 'craft-epic-level']) {
  const el = $(id);
  if (el) { el.onchange = () => updateAdvancedSummary(); el.oninput = () => updateAdvancedSummary(); }
}
if ($('craft-epic-clear')) $('craft-epic-clear').onclick = () => {
  const previous = craftEpic?.templateId;
  if (previous) forgetSavedEpic(previous);
  craftEpic = null;
  if ($('craft-epic-template')) $('craft-epic-template').value = '';
  renderCraftEpic();
  show('已清除自定义史诗参数。');
};
if ($('craft-reset')) $('craft-reset').onclick = () => {
  $('mail-sender').value = ''; $('mail-title').value = ''; $('mail-body').value = ''; $('mail-gold').value = '0';
  $('craft-quality').value = ''; $('craft-reinforce').value = '0'; $('craft-forge').value = '0';
  $('craft-amp-type').value = '0'; $('craft-amp-val').value = '0';
  updateAdvancedSummary();
};
if ($('send-gold-only')) $('send-gold-only').onclick = createGoldOnlyGrant;
if ($('fav-clear')) $('fav-clear').onclick = () => { if (confirm('确定清空本地收藏夹？')) saveFavs([]); };

// 检视与邮箱清理
if ($('inspect-refresh')) $('inspect-refresh').onclick = () => { const ch = focusedCharacter(); if (ch) loadInspect(ch.characterId); };
if ($('inspect-goto-maint')) $('inspect-goto-maint').onclick = () => switchPane('pane-wallet');
if ($('mail-select-safe')) $('mail-select-safe').onclick = () => {
  if (!currentInspect) return;
  selectedMailIds.clear();
  for (const m of currentInspect.mails) if (m.safeDeletable) selectedMailIds.add(m.mailId);
  $('tbody-mails')?.querySelectorAll('input').forEach(cb => { if (cb.dataset?.mailId) cb.checked = selectedMailIds.has(cb.dataset.mailId); });
  updateMailDeleteButtons();
};
if ($('mail-select-clear')) $('mail-select-clear').onclick = () => {
  selectedMailIds.clear();
  $('tbody-mails')?.querySelectorAll('input').forEach(cb => { if (cb.dataset?.mailId) cb.checked = false; });
  updateMailDeleteButtons();
};
if ($('mail-delete-safe')) $('mail-delete-safe').onclick = () => {
  const ids = [...selectedMailIds];
  runMaintenance({ kind: 'DeleteMails', mailIds: ids, forceDelete: false },
    `确定安全删除选中的 ${ids.length} 封已领/过期邮件？`);
};
if ($('mail-delete-force')) $('mail-delete-force').onclick = () => {
  const ids = [...selectedMailIds];
  runMaintenance({ kind: 'DeleteMails', mailIds: ids, forceDelete: true },
    `【高危确认】强制删除选中的 ${ids.length} 封邮件（包含可能未领取的附件/金币或异常占位邮件）？删除后不可恢复！`);
};

// 点券、110主线与单角色运维
if ($('credit-form')) $('credit-form').onsubmit = e => { e.preventDefault(); createCredit(); };
document.querySelectorAll('[data-credit-preset]').forEach(btn => {
  if (btn.dataset?.creditPreset) btn.onclick = () => { $('credit-amount').value = btn.dataset.creditPreset; };
});
if ($('quest-chapter-select')) $('quest-chapter-select').onchange = () => { updateQuestChapterSummary(); updateSendButtons(); };
if ($('quest-chapter-form')) $('quest-chapter-form').onsubmit = e => { e.preventDefault(); applyQuestChapter(); };

document.querySelectorAll('[data-maint-fill]').forEach(btn => {
  if (btn.dataset?.maintFill) {
    btn.onclick = () => {
      const [field, val] = btn.dataset.maintFill.split(':');
      if ($('maint-' + field)) $('maint-' + field).value = val;
    };
  }
});
if ($('maint-wallet-form')) $('maint-wallet-form').onsubmit = e => {
  e.preventDefault();
  const ceraDelta = Number($('maint-cera').value || 0);
  const goldDelta = Number($('maint-gold').value || 0);
  const coinDelta = Number($('maint-coin').value || 0);
  if (!ceraDelta && !goldDelta && !coinDelta) { show('点券、金币、复活币变动不能全为 0。', true); return; }
  const ch = focusedCharacter();
  runMaintenance({ kind: 'WalletDelta', ceraDelta, goldDelta, coinDelta },
    `确定对角色「${ch?.name}」(#${ch?.characterId}) 执行货币变动？\n点券 ${ceraDelta >= 0 ? '+' : ''}${ceraDelta} · 金币 ${goldDelta >= 0 ? '+' : ''}${goldDelta} · 复活币 ${coinDelta >= 0 ? '+' : ''}${coinDelta}`);
};
// 一键满收集箱 / 满护石符文 / 满仓库
if ($('maint-fill-collectbox')) $('maint-fill-collectbox').onclick = () => {
  const ch = focusedCharacter(); if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  runMaintenance({ kind: 'FillCollectBox' }, `确定为角色「${ch.name}」(#${ch.characterId}) 一键填满全部已开放收集箱页签（晴空之岚等全部宝珠）？\n若客户端停在选角/登录界面，会自动断开这条空闲连接并在写入后提示你重新登录；若已在游戏中则直接生效，需切图或重新进入角色后在游戏内查看。`);
};
if ($('maint-fill-runes')) $('maint-fill-runes').onclick = () => {
  const ch = focusedCharacter(); if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  runMaintenance({ kind: 'FillTalismanRunes' }, `确定为角色「${ch.name}」(#${ch.characterId}) 自动穿戴 3 个神器护石 + 9 个灿烂符文（按当前职业与转职匹配）？\n已有的护石/符文会保留，只补空槽位；无法辨认/超出部分放背包。在线角色需切图或重登后在护石界面查看。`);
};
if ($('maint-fill-storage')) $('maint-fill-storage').onclick = () => {
  const ch = focusedCharacter(); if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  runMaintenance({ kind: 'FillStorageCapacity' }, `确定为角色「${ch.name}」(#${ch.characterId}) 把仓库容量全部拉满？\n个人仓库/扩展仓库 → 264 格，账号金库 → 256 格，背包扩展 → 24。`);
};
if ($('maint-unlock-slots')) $('maint-unlock-slots').onclick = () => {
  const ch = focusedCharacter(); if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  runMaintenance({ kind: 'UnlockEquipmentSlots' }, `确定为角色「${ch.name}」(#${ch.characterId}) 解锁辅助装备、魔法石、耳环三个装备槽？\n（完成任务 649/650/2636；在线角色需重选角色后生效）`);
};
if ($('maint-fatigue-submit')) $('maint-fatigue-submit').onclick = () => {
  const ch = focusedCharacter();
  runMaintenance({ kind: 'RestoreFatigue' }, `确定将角色「${ch?.name}」(#${ch?.characterId}) 恢复至满疲劳？`);
};
if ($('maint-level-form')) $('maint-level-form').onsubmit = e => {
  e.preventDefault();
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  const level = Number($('maint-level')?.value || 0);
  if (!Number.isSafeInteger(level) || level < 1 || level > 110) { show('目标等级须为 1–110 的整数。', true); return; }
  const cur = currentInspect && currentInspect.characterId === ch.characterId ? currentInspect.level : null;
  if (cur === level) { show('目标等级与当前等级一致，无需调整。', true); return; }
  runMaintenance({ kind: 'SetLevel', level },
    `确定将角色「${ch.name}」(#${ch.characterId}) 等级${cur ? ` ${cur} → ${level}` : ` 设为 ${level}`}？\n将同步经验、成长属性与升级 SP/TP，并补齐可学技能；在线角色需返回选角界面重新进入后生效。`)
    .then(() => { if ($('maint-level')) $('maint-level').value = ''; });
};
document.querySelectorAll('[data-contract-days]').forEach(btn => {
  if (btn.dataset?.contractDays !== undefined) btn.onclick = () => { $('maint-contract-days').value = btn.dataset.contractDays; };
});
if ($('maint-contract-form')) $('maint-contract-form').onsubmit = e => {
  e.preventDefault();
  const contractType = Number($('maint-contract-type').value);
  const contractDays = Number($('maint-contract-days').value);
  const label = $('maint-contract-type').selectedOptions?.[0]?.textContent || contractType;
  const ch = focusedCharacter();
  runMaintenance({ kind: 'SetContract', contractType, contractDays },
    `确定为账号「${ch?.account}」（经由角色 ${ch?.name}）设置 ${label} 为 ${contractDays === 0 ? '立即清空' : contractDays + ' 天'}？`);
};
if ($('maint-skill-form')) $('maint-skill-form').onsubmit = e => {
  e.preventDefault();
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  const spRaw = ($('maint-sp')?.value || '').trim();
  const tpRaw = ($('maint-tp')?.value || '').trim();
  if (spRaw === '' && tpRaw === '') { show('SP 和 TP 至少填写一项。', true); return; }
  const payload = { kind: 'SetSkillPoints' };
  const parts = [];
  if (spRaw !== '') {
    const sp = Number(spRaw);
    if (!Number.isSafeInteger(sp) || sp < 0 || sp > 65535) { show('SP 须为 0–65535 的整数。', true); return; }
    payload.sp = sp; parts.push(`SP=${sp}`);
  }
  if (tpRaw !== '') {
    const tp = Number(tpRaw);
    if (!Number.isSafeInteger(tp) || tp < 0 || tp > 65535) { show('TP 须为 0–65535 的整数。', true); return; }
    payload.tp = tp; parts.push(`TP=${tp}`);
  }
  runMaintenance(payload, `确定设置角色「${ch.name}」(#${ch.characterId}) 的 ${parts.join('、')}？`).then(() => {
    if ($('maint-sp')) $('maint-sp').value = '';
    if ($('maint-tp')) $('maint-tp').value = '';
  });
};

// 角色转职（GM 强制）
if ($('maint-job')) $('maint-job').onchange = () => {
  renderJobSelects(false);
  const jobSel = $('maint-job'), branchSel = $('maint-job-branch');
  const target = Number(jobSel?.value || 0);
  const currentJob = focusedJobId();
  if (target && currentJob !== null && target !== currentJob && branchSel) {
    const curBranch = currentInspect && focusedCharacter() && currentInspect.characterId === focusedCharacter().characterId
      ? (currentInspect.growType & 15) : 0;
    const opts = [...branchSel.options].filter(o => o.value !== '' && !o.disabled);
    const match = curBranch && opts.find(o => Number(o.value) === curBranch);
    if (match) branchSel.value = match.value;
    else if (opts.length) branchSel.value = opts[0].value;
  }
  updateJobInfo();
};
if ($('maint-job-form')) $('maint-job-form').onsubmit = e => {
  e.preventDefault();
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  const jobRaw = $('maint-job')?.value || '';
  const branchRaw = $('maint-job-branch')?.value || '';
  const stageRaw = $('maint-job-stage')?.value || '';
  if (jobRaw === '' && branchRaw === '' && stageRaw === '') {
    show('目标职业、转职分支、觉醒阶段至少选择一项。', true); return;
  }
  const cur = currentInspect && currentInspect.characterId === ch.characterId ? currentInspect : null;
  const payload = { kind: 'SetJob' };
  const parts = [];
  let targetJob = null;
  if (jobRaw !== '') {
    targetJob = Number(jobRaw);
    if (!Number.isSafeInteger(targetJob) || targetJob < 0 || targetJob > 16) { show('目标职业无效。', true); return; }
    payload.job = targetJob; parts.push(`职业 → ${jobText(targetJob)}`);
  }
  if (branchRaw !== '' || stageRaw !== '') {
    if (!cur && (branchRaw === '' || stageRaw === '')) {
      show('尚未读取到当前角色的分支/觉醒信息，请稍候或先到「角色检视」刷新后再试。', true); return;
    }
    const branch = branchRaw !== '' ? Number(branchRaw) : (cur.growType & 15);
    const stage = stageRaw !== '' ? Number(stageRaw) : (cur.growType >> 4);
    if (!Number.isSafeInteger(branch) || branch < 1 || branch > 5 || stage < 0 || stage > 3) {
      show('转职分支或觉醒阶段无效。', true); return;
    }
    payload.growType = (stage << 4) | branch;
    const shownJob = targetJob ?? ch.job;
    parts.push(`转职 → ${branchNameOf(shownJob, branch)}（分支 ${branch}）· ${awakenStageNames[stage] ?? '觉醒阶段 ' + stage}`);
  } else if (targetJob !== null && cur) {
    // 只改基础职业时保持当前分支与觉醒阶段
    payload.growType = cur.growType;
    parts.push(`保持 ${branchNameOf(targetJob, cur.growType & 15)} · ${awakenStageNames[cur.growType >> 4] ?? '觉醒阶段 ' + (cur.growType >> 4)}`);
  }
  runMaintenance(payload, `确定对角色「${ch.name}」(#${ch.characterId}) 执行转职？\n${parts.join('、')}\n在线角色需返回选角界面重新进入以刷新职业；若穿戴装备不适用于目标职业会被拒绝。`);
};

// 角色复制
if ($('copy-char-form')) $('copy-char-form').onsubmit = async e => {
  e.preventDefault();
  if (!canDeliver()) return;
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  const newName = ($('copy-char-name')?.value || '').trim();
  if (newName.length < 2 || newName.length > 30) { show('新角色名须为 2–30 个字符。', true); return; }
  if (!confirm(`确定将角色「${ch.name}」(#${ch.characterId}) 复制为新角色「${newName}」？\n请确认已完全关闭游戏客户端（角色必须离线），复制后邮箱与拍卖挂单会清空。`)) return;
  busy = true; updateSendButtons();
  try {
    const res = await api('/api/s9a1/copy-character', { characterId: ch.characterId, newName });
    show(res.message || `角色复制成功：新角色 #${res.newCharacterId}`);
    if ($('copy-char-name')) $('copy-char-name').value = '';
    await refreshFull().catch(() => {});
  } catch (error) { show(error.message, true); }
  finally { busy = false; updateSendButtons(); }
};

// 未央定制
if ($('weiyang-template')) $('weiyang-template').onchange = renderWeiyangSlots;
if ($('weiyang-form')) $('weiyang-form').onsubmit = e => { e.preventDefault(); createWeiyangGrant(); };

// 自定义史诗定制
if ($('epic-load')) $('epic-load').onclick = () => {
  const id = Number($('epic-template-id')?.value || 0);
  if (!Number.isSafeInteger(id) || id <= 0) { show('请输入有效的物品模板 ID。', true); return; }
  openEpic(id);
};
if ($('epic-template-id')) $('epic-template-id').onkeydown = e => {
  if (e.key === 'Enter') { e.preventDefault(); $('epic-load')?.click(); }
};
if ($('epic-growth-level')) {
  $('epic-growth-level').oninput = updateEpicSubmit;
  $('epic-growth-level').onchange = updateEpicSubmit;
}
if ($('epic-form')) $('epic-form').onsubmit = e => { e.preventDefault(); createEpicGrant(); };

// 在线与公告
if ($('online-refresh')) $('online-refresh').onclick = () => loadOnline().catch(e => show(e.message, true));
document.querySelectorAll('[data-notice-tpl]').forEach(btn => {
  if (btn.dataset?.noticeTpl) {
    btn.onclick = () => {
      $('notice-text').value = btn.dataset.noticeTpl;
      if ($('notice-bytes')) $('notice-bytes').textContent = `${$('notice-text').value.length} / 256 字`;
    };
  }
});
if ($('notice-text')) $('notice-text').oninput = () => {
  if ($('notice-bytes')) $('notice-bytes').textContent = `${$('notice-text').value.length} / 256 字`;
};
if ($('notice-form')) $('notice-form').onsubmit = async e => {
  e.preventDefault();
  const text = $('notice-text').value.trim();
  const characterId = Number($('notice-target').value || 0);
  if (!text) { show('公告内容不能为空。', true); return; }
  const targetLabel = characterId === 0 ? '全服所有在线玩家' : ($('notice-target').selectedOptions?.[0]?.textContent || `#${characterId}`);
  if (!confirm(`确定向「${targetLabel}」发送系统弹窗公告？\n\n${text}`)) return;
  try {
    const res = await api('/api/s9a1/notice', { text, characterId });
    show(`系统公告发送完成：已送达 ${res.sentCount} 人${res.failedCount ? `（失败 ${res.failedCount}）` : ''}`);
  } catch (err) { show(err.message, true); }
};

// 审计与本地记录
if ($('audit-filter-form')) $('audit-filter-form').onsubmit = e => { e.preventDefault(); loadAudit(0).catch(err => show(err.message, true)); };
if ($('audit-prev')) $('audit-prev').onclick = () => loadAudit(Math.max(0, auditPage - 1)).catch(err => show(err.message, true));
if ($('audit-next')) $('audit-next').onclick = () => loadAudit(auditPage + 1).catch(err => show(err.message, true));
if ($('audit-export-csv')) $('audit-export-csv').onclick = exportAuditCsv;
if ($('records-hide-done')) $('records-hide-done').onchange = renderRecords;
if ($('records-clear-done')) $('records-clear-done').onclick = () => {
  GmBatch.removeRecords(localStorage, r => !GmBatch.pending(r));
  renderRecords();
  show('已清理已完成的本地回执记录。');
};
if ($('records-clear-all')) $('records-clear-all').onclick = () => {
  if (!confirm('确定清空浏览器本地保存的全部发放回执记录？（不影响已发放的邮件/点券与服务端审计日志）')) return;
  localStorage.removeItem(GmBatch.storageKey);
  renderRecords();
  show('已清空全部本地回执缓存。');
};

// 启动初始化
initFastToggle();
const initHash = typeof location !== 'undefined' && location.hash ? location.hash.slice(1) : 'pane-items';
switchPane(initHash, false);
renderFavs();
renderCart();
renderRecentSearches();
renderCategoryTree();
updateAdvancedSummary();
refreshFull();
}
