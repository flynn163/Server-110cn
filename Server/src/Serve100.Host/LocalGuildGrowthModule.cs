using System.Globalization;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGuildGrowthModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:17}
                ?new(route.Key,new ChatHandler(route.Value)):route;
        foreach(var route in Routes())yield return route;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{73,265,346,753,LocalGuildHallActionPackets.Opcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==LocalGuildHallActionPackets.Opcode)return HallAction(packet,context,token);
            var request=LocalGuildProgressPackets.Read(packet.Opcode,packet.Body);
            if(packet.Opcode==346&&request.DonationGold<=0)return Reject(packet,context,false,"捐献金额须为正整数，单次最多1000万金币，且为1000的整数倍。",token);
            uint argument=packet.Opcode==346?(uint)request.DonationGold:request.ContentId;
            return Execute(packet,context,new(packet.Opcode,argument,packet.Sequence,context.NativeRequestPosition,context.NativeRequestIsNew)
                {NativeInput=Input(packet)},false,token);
        }
    }
    private static ValueTask<RouteResult> HallAction(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalGuildHallAction request;
        try{request=LocalGuildHallActionPackets.Read(packet.Body);}
        catch(ProtocolException error)
        {return Reject(packet,context,false,"公会大厅请求格式有误，请重新打开面板后重试。",token,error.Message);}
        if(request.Action!=LocalGuildHallActionPackets.Upgrade||request.NpcId!=LocalGuildGrowthRules.GuildGuardianNpc)
            return Reject(packet,context,false,"此项公会大厅操作尚未开放。",token,
                "Guild hall action is not enabled",LocalGuildHallActionPackets.Result(request.Action,14));
        return Execute(packet,context,new(packet.Opcode,request.NpcId,packet.Sequence,context.NativeRequestPosition,context.NativeRequestIsNew)
            {NativeInput=FormattableString.Invariant($"wire:{packet.Opcode}:{Convert.ToHexString(packet.Body.AsSpan(13))}")},false,token);
    }
    private sealed class ChatHandler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var chat=LocalChatPackets.Read(packet.Body);
            if(chat.Kind is not (3 or 6))return await inner.HandleAsync(packet,context,token);
            bool donation=CommandText(chat.Text,"/公会捐献 ",out uint argument,out bool valid);
            ushort? capacity=null;
            if(!donation)
            {
                if(!CommandText(chat.Text,"/公会扩容 ",out argument,out valid))return await inner.HandleAsync(packet,context,token);
                capacity=valid&&argument is 500 or 700 or 1000?(ushort)argument:null;
                valid=capacity is not null;
                argument=capacity switch{500=>16,700=>17,1000=>18,_=>0};
            }
            if(!valid)
                return await Reject(packet,context,true,donation
                    ?"用法：/公会捐献 金额。金额须为正整数，单次最多1000万金币，且为1000的整数倍。"
                    :"用法：/公会扩容 500、/公会扩容 700 或 /公会扩容 1000。须逐级购买并具备足够公会点。",token);
            if(!LocalChatRules.Ready(context.Session.Snapshot))
                return await Reject(packet,context,true,"当前角色尚未就绪，请进入城镇后再进行公会操作。",token);
            return await Execute(packet,context,new(donation?(ushort)346:(ushort)753,argument,packet.Sequence,context.NativeRequestPosition,context.NativeRequestIsNew)
                {NativeInput=Input(packet),ExpectedMemberCapacity=capacity},true,token);
        }
    }
    internal static bool CommandText(string text,string prefix,out uint amount,out bool valid)
    {
        amount=0;valid=false;
        if(!text.StartsWith(prefix,StringComparison.Ordinal))return false;
        var value=text.AsSpan(prefix.Length);
        if(value.IsEmpty||value.IndexOfAny(" \t\r\n".AsSpan())>=0)return false;
        if(value.Length>10)return true;
        Span<char> normalized=stackalloc char[value.Length];
        for(int i=0;i<value.Length;i++)
        {
            char c=value[i];normalized[i]=c is >= '０' and <= '９'?(char)('0'+c-'０'):c;
            if(normalized[i] is <'0' or >'9')return true;
        }
        valid=int.TryParse(normalized,NumberStyles.None,CultureInfo.InvariantCulture,out int parsed)&&parsed>0;
        if(valid)amount=(uint)parsed;return true;
    }
    private static string Input(WirePacket packet)=>FormattableString.Invariant($"wire:{packet.Opcode}:{Convert.ToHexString(packet.Body)}");
    private static ValueTask<RouteResult> Execute(WirePacket packet,RouteContext context,LocalGuildGrowthCommand command,bool chat,CancellationToken token)
        =>LocalSessionProjectionGate.RunAsync(context,token,()=>ExecuteOwned(packet,context,command,chat,token));

    private static async ValueTask<RouteResult> ExecuteOwned(WirePacket packet,RouteContext context,LocalGuildGrowthCommand command,bool chat,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(command,token);
        var outcome=result.Outcome as LocalGuildGrowthOutcome??throw new ProtocolException("Guild growth owner omitted its result");
        if(outcome.Result==LocalGuildGrowthStatus.LeaseLost)throw new ProtocolException("Guild growth account lease lost");
        bool hallAction=command.Opcode==LocalGuildHallActionPackets.Opcode;
        if(outcome.Result is not (LocalGuildGrowthStatus.Changed or LocalGuildGrowthStatus.Replayed))
            return await Reject(packet,context,chat,RejectionNotice(outcome),token,outcome.Reason??outcome.Result.ToString(),
                hallAction?LocalGuildHallActionPackets.Result(LocalGuildHallActionPackets.Upgrade,HallError(outcome.Reason)):null);
        if(outcome.Guild is not {} guild||outcome.Progress is not {} progress||outcome.Cargo is null||outcome.Assets is null)
            throw new ProtocolException("Committed guild growth omitted its complete projection");
        byte[] accepted=hallAction?LocalGuildHallActionPackets.Result(LocalGuildHallActionPackets.Upgrade)
            :chat?LocalChatPackets.Reply(true):command.Opcode==753?LocalGuildProgressPackets.ContentPurchased(command.Argument):LocalGuildPackets.Accepted();
        var hall=hallAction?outcome.Hall??throw new ProtocolException("Committed guild guardian upgrade omitted its hall state"):null;
        var info=LocalGuildModule.InfoView(guild with{Progress=progress,Hall=hall??guild.Hall});
        var frames=new List<byte[]>{Frame(1,packet.Opcode,accepted),Frame(0,70,LocalGuildPackets.Info(
            info,outcome.Account.Selected!.Gameplay.Guild!.Grade,context.Client110Bridge))};
        if(hall is not null)frames.Add(LocalGuildModule.HallFrame(hall,packet.Sequence));
        if(outcome.CargoChanged&&outcome.Account.Selected!.Gameplay.Guild!.Grade is >=1 and <=4)frames.Add(Frame(0,237,LocalGuildCargoPackets.Snapshot(outcome.Cargo.Capacity,
            outcome.Cargo.Items.Select(LocalAssetsModule.ItemView).ToArray(),false,context.Client110Bridge)));
        if(outcome.PersonalChanged)frames.Add(Frame(0,13,context.Client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(outcome.Assets):LocalAssetsModule.BagPacket(outcome.Assets)));
        if(command.Opcode==265)
        {
            var actor=LocalEntryModule.View(outcome.Account.Selected!);
            frames.Add(Frame(0,2,LocalActorProjection.Mode0(context,actor)));
            if(context.Client110Bridge)
            {
                frames.Add(Frame(0,2,LocalActorProjection.Mode1(context,actor,true,outcome.Assets)));
                foreach(var (wornOpcode,wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(
                    outcome.Account.Selected!,outcome.Assets,petNames:context.PetNames))
                    frames.Add(Frame(0,wornOpcode,wornBody));
            }
            else
            {
                frames.Add(Frame(0,2,LocalActorProjection.Mode3(context,actor)));
                foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))frames.Add(Frame(0,row.Opcode,row.Body));
            }
        }
        if(command.Opcode==346)
        {
            string text=outcome.Result==LocalGuildGrowthStatus.Replayed?"该笔捐献已处理。":"公会金币捐献成功。";
            text+=FormattableString.Invariant($"本服兼容金币基金余额：{progress.LegacyGoldFund}金币。");
            frames.Add(Frame(0,488,LocalServerNoticePackets.Announcement(text)));
        }
        if(command.ExpectedMemberCapacity is not null)
        {
            string text=outcome.Result==LocalGuildGrowthStatus.Replayed?"该笔公会扩容已处理。":"公会会员容量扩容成功。";
            text+=FormattableString.Invariant($"当前会员容量：{progress.MemberCapacity}人，公会点余额：{progress.GuildPoints}。");
            frames.Add(Frame(0,488,LocalServerNoticePackets.Announcement(text)));
        }
        foreach(var frame in frames)await context.SendAsync(frame,token);
        await context.RecordResultAsync("LocalGuildGrowth"+outcome.Result,
            $"wire={packet.Opcode}; business={command.Opcode}; guild={guild.Id}; legacyFund={progress.LegacyGoldFund}; publicFunds={progress.PublicFunds}; UI=NOT_OBSERVED");
        return new("LocalGuildGrowth"+outcome.Result);
        byte[] Frame(byte kind,ushort opcode,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body);
    }
    private static uint HallError(string? reason)=>reason switch
    {
        "Guild guardian upgrade is already in progress"=>18,
        "Guild guardian upgrade resources are insufficient"=>22,
        _=>14
    };
    private static string RejectionNotice(LocalGuildGrowthOutcome outcome)
    {
        if(outcome.Result==LocalGuildGrowthStatus.PersistenceFailure)return "公会操作暂时无法保存，请稍后重试。";
        if(outcome.GuardianRequirements is {} requirements)
        {
            if(outcome.Reason=="Guild guardian upgrade level requirement is unmet")
                return FormattableString.Invariant($"守护石升级条件未满足。当前为{GuildClassName(requirements.CurrentClass)}Lv.{requirements.CurrentLevel}，需要{GuildClassName(requirements.RequiredClass)}Lv.{requirements.RequiredLevel}。");
            var missing=new List<string>();
            if(requirements.CurrentFunds<requirements.RequiredFunds)
                missing.Add(FormattableString.Invariant($"公会资金现有{requirements.CurrentFunds}，需{requirements.RequiredFunds}"));
            if(requirements.CurrentCrystal<requirements.RequiredCrystal)
                missing.Add(FormattableString.Invariant($"纯粹的结晶体现有{requirements.CurrentCrystal}，需{requirements.RequiredCrystal}"));
            if(missing.Count>0)return string.Join("；",missing)+"，无法升级守护石。";
        }
        return outcome.Reason switch
        {
            "Guild growth requires a ready town owner without an active trade"=>"请在城镇就绪且交易结束后进行公会操作。",
            "Guild growth requires membership"=>"当前角色尚未加入公会，无法进行这项操作。",
            "Guild growth membership changed before commit"=>"公会成员资格已变化，请刷新公会信息后重试。",
            "Guild growth payment rule is not yet verified for this command"=>"此项公会功能尚未开放。",
            "Guild content purchase requires master or vice master"=>"仅公会会长或副会长可以购买这项扩容。",
            "Guild points are insufficient"=>"公会点不足，无法购买这项扩容。",
            "Guild member expansion requires its unpurchased next tier"=>"公会会员容量须逐级扩充，请选择下一个未购买的档位。",
            "Guild cargo tier upgrade requires the current master"=>"仅公会会长可以升级公会仓库。",
            "Guild cargo capacity has no declared upgrade tier"=>"当前公会仓库容量没有可用的升级档位。",
            "Guild cargo personal power-war balance is unknown or insufficient"=>"个人公会战点不足或无法核实，暂时无法升级公会仓库。",
            "Guild cargo upgrade gold is insufficient"=>"角色金币不足，无法升级公会仓库。",
            "Guild cargo upgrade coupons are insufficient"=>"可用的公会仓库扩容券不足。",
            "Guild guardian promotion requires the current master"=>"仅现任公会会长可以升级守护石。",
            "Guild guardian upgrade is already in progress"=>"守护石正在升级，请等待升级完成。",
            "Guild guardian upgrade is at maximum level"=>"守护石已达到最高等级。",
            "Local compatibility guild gold fund is full"=>"本次捐献将超过公会金币基金上限。",
            _=>"公会操作未完成，请刷新公会信息后重试。"
        };
    }
    private static string GuildClassName(byte guildClass)=>guildClass switch
    {
        0=>"初级公会",1=>"中级公会",2=>"高级公会",3=>"守护之翼",4=>"征服之翼",
        _=>"公会"
    };
    private static async ValueTask<RouteResult> Reject(WirePacket packet,RouteContext context,bool chat,string text,CancellationToken token,
        string? reason=null,byte[]? result=null)
    {
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
            result??(chat?LocalChatPackets.Reply(false):LocalGuildPackets.Rejected())),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,packet.Sequence,LocalServerNoticePackets.Announcement(text)),token);
        await context.RecordResultAsync("LocalGuildGrowthRejected",$"wire={packet.Opcode}; reason={reason}; UI=NOT_OBSERVED");
        return new("LocalGuildGrowthRejected",reason);
    }
}
