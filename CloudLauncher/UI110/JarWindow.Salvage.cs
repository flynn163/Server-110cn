using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DNF110.Danjin;

namespace DNF110.CloudLauncher;

public partial class JarWindow
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private readonly DispatcherTimer keyTimer=new() {Interval=TimeSpan.FromMilliseconds(32)};

    private void WatchShortcut(uint gamePid)
    {
        bool held=false;
        keyTimer.Tick+=(_,_)=>
        {
            if (closing) return;
            GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
            if (!IsActive && pid!=gamePid) { held=false; return; }
            bool down=(GetAsyncKeyState(0xC0)&0x8000)!=0;
            bool press=down&&!held;
            held=down;
            if(!press)return;
            if(IsActive && WindowState!=WindowState.Minimized) Dismiss();
            else Present();
        };
        keyTimer.Start();
    }

    private void Dismiss()
    {
        shown=false;
        if(standalone)WindowState=WindowState.Minimized;
        else Hide();
    }

    private void SwitchPanel(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        SelectPage(sender==SalvageTab);
        LoadPage();
    }

    private void SelectPage(bool salvage)
    {
        SalvagePane.Visibility=salvage?Visibility.Visible:Visibility.Collapsed;
        JarPane.Visibility=salvage?Visibility.Collapsed:Visibility.Visible;
        foreach(var tab in new[]{JarTab,SalvageTab})
        {
            bool active=(tab==SalvageTab)==salvage;
            tab.Content=new TextBlock {Text=tab==SalvageTab?"批量分解":"土罐开盒",FontWeight=FontWeights.SemiBold,
                Foreground=(Brush)FindResource(active?"GoldBrush":"MutedBrush")};
            tab.Background=active?new SolidColorBrush(Color.FromRgb(62,49,43)):Brushes.Transparent;
            tab.IsHitTestVisible=tab.Focusable=!active;
        }
        UpdateButtons();
    }

    private void LoadPage()
    {
        if(busy || closing)return;
        if(SalvagePane.Visibility==Visibility.Visible)
        {
            if(!unconfirmed)_=ReadBagAsync(new("salvageList"));
        }
        else if(!pending)_=RunAsync(new("list"));
    }

    private static readonly (int Grade,string Label,string Color)[] Qualities=[
        (0,"普通","#DFDDE6"),(1,"高级","#7ABFFF"),(2,"稀有","#C998FF"),(3,"神器","#FF87DC"),
        (5,"勇者","#E7B383"),(6,"传说","#FFA554"),(4,"史诗","#FFDF67")];
    private string? digest;
    private Guid operation;
    private bool unconfirmed;
    private bool reviewing;
    private Expander? protectedList;
    private readonly List<(SalvageItem Item,CheckBox Box)> choices=[];
    private IEnumerable<SalvageItem> Selected()=>choices.Where(c=>c.Box.IsChecked==true).Select(c=>c.Item);

    private void ShowGear(JarReply? reply)
    {
        reviewing=false;
        protectedList=null;
        choices.Clear();
        Grades.Children.Clear();
        Gear.Children.Clear();
        BagScroll.ScrollToHome();
        digest=reply?.Preview;
        BagCharacter.Text=reply?.Character??"装备分解";
        NoGear.Visibility=Visibility.Visible;
        NoGear.Text="请刷新背包";
        if(reply?.Equipment is not {} ordinary)return;
        var rows=ordinary.Concat(reply.AdditionalEquipment??[]).OrderBy(r=>r.Slot).ToArray();
        if(reply.Protected is {Length:>0} blocked)
        {
            var reasons=new StackPanel {Margin=new(4,5,0,3)};
            foreach(var entry in blocked)
            {
                var line=new DockPanel {Margin=new(0,4,0,4)};
                var reason=new TextBlock {Text=entry.Reason,Foreground=(Brush)FindResource("WarnBrush"),
                    TextWrapping=TextWrapping.Wrap,MaxWidth=146,Margin=new(8,0,0,0)};
                DockPanel.SetDock(reason,Dock.Right);
                line.Children.Add(reason);
                line.Children.Add(new TextBlock {Text=$"{entry.Slot}   {entry.Name}",TextWrapping=TextWrapping.Wrap,
                    Foreground=(Brush)FindResource("MutedBrush")});
                reasons.Children.Add(line);
            }
            protectedList=new Expander {Header=$"已保护 {blocked.Length} 件 · 查看原因",Content=reasons,
                IsExpanded=rows.Length==0,Foreground=(Brush)FindResource("GoldBrush"),Margin=new(0,4,0,6)};
            Gear.Children.Add(protectedList);
        }
        foreach(var (grade,label,color) in Qualities)
        {
            Brush brush=(Brush)new BrushConverter().ConvertFromString(color)!;
            var group=rows.Where(x=>x.Rarity==grade).ToArray();
            var toggle=new CheckBox {Tag=grade,Content=new TextBlock {Text=$"{label}  {group.Length}",Foreground=brush},
                IsEnabled=group.Length>0,Opacity=group.Length>0?1:.45,Margin=new(0,6,0,6)};
            Grades.Children.Add(toggle);
            toggle.Click+=(_,_)=>{
                bool include=toggle.IsChecked==true;
                foreach(var c in choices.Where(c=>c.Item.Rarity==grade))c.Box.IsChecked=include;
                UpdateSelection();
            };
            foreach(var item in group)
            {
                var details=$"{item.Name}  ·  Lv.{item.Level}  ·  #{item.Template}";
                var line=new StackPanel {Orientation=Orientation.Horizontal};
                line.Children.Add(new TextBlock {Text=$"{item.Slot}",Width=32,Foreground=(Brush)FindResource("MutedBrush")});
                line.Children.Add(new TextBlock {Text=label,Foreground=brush,Width=48});
                line.Children.Add(new TextBlock {Text=$"Lv.{item.Level}",Width=54,Foreground=(Brush)FindResource("MutedBrush")});
                var name=new StackPanel {MaxWidth=212};
                name.Children.Add(new TextBlock {Text=item.Name,Foreground=brush,TextWrapping=TextWrapping.Wrap});
                if(item.Note is {Length:>0} note)
                    name.Children.Add(new TextBlock {Text=note,Foreground=(Brush)FindResource("WarnBrush"),FontSize=12});
                line.Children.Add(name);
                var box=new CheckBox {Content=line,Margin=new(0,7,0,7),ToolTip=details};
                box.Click+=(_,_)=>{
                    toggle.IsChecked=choices.Where(c=>c.Item.Rarity==grade).All(c=>c.Box.IsChecked==true);
                    UpdateSelection();
                };
                choices.Add((item,box));
                Gear.Children.Add(box);
            }
        }
        NoGear.Visibility=choices.Count==0 && protectedList==null?Visibility.Visible:Visibility.Collapsed;
        NoGear.Text="没有符合条件的装备";
    }

    private void UpdateSelection()
    {
        int count=Selected().Count();
        JarTab.IsEnabled=SalvageTab.IsEnabled=BagRefresh.IsEnabled=!busy;
        Grades.IsEnabled=Gear.IsEnabled=!busy && !unconfirmed && !reviewing;
        BagReceipt.IsEnabled=!busy && operation!=Guid.Empty;
        ClearGear.IsEnabled=Review.IsEnabled=!busy && !unconfirmed && count>0 && digest is {Length:64};
        Review.Content=reviewing?$"确认分解  {count} 件":$"预览分解  {count} 件";
        ClearGear.Content=reviewing?"返回修改":"清空选择";
    }

    private void SetReview(bool review)
    {
        reviewing=review;
        foreach(var c in choices)c.Box.Visibility=!review || c.Box.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        if(protectedList!=null)protectedList.Visibility=review?Visibility.Collapsed:Visibility.Visible;
        Grades.Visibility=review?Visibility.Collapsed:Visibility.Visible;
        BagHint.Text=review?"以下装备将永久分解，请核对角色、格子和装备名称。":"勾选品质后可逐件取消。";
        BagScroll.ScrollToHome();
        UpdateSelection();
    }

    private void ClearGear_Click(object sender,RoutedEventArgs e)
    {
        if(!reviewing)
        {
            foreach(var c in choices)c.Box.IsChecked=false;
            foreach(CheckBox box in Grades.Children)box.IsChecked=false;
        }
        SetReview(false);
    }

    private async void Review_Click(object sender,RoutedEventArgs e)
    {
        if(busy || unconfirmed || !Review.IsEnabled)return;
        if(!reviewing){SetReview(true);return;}
        var slots=Selected().Select(item=>item.Slot).ToArray();
        int extra=Selected().Count(item=>item.Note!=null);
        string notice=extra>0?$"\n其中 {extra} 件为兑换史诗或未净化装备。":"";
        if(MessageBox.Show(this,$"角色「{BagCharacter.Text}」将分解预览中的 {slots.Length} 件装备。{notice}\n分解后无法恢复，继续吗？",
            "确认分解",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes || closing)return;
        operation=Guid.NewGuid();
        BagOperation.Text=operation.ToString("N");
        unconfirmed=true;
        await ReadBagAsync(new("salvage",operation,digest,slots.Length,slots));
    }

    private async void BagReceipt_Click(object sender,RoutedEventArgs e)
    {
        if(operation!=Guid.Empty)await ReadBagAsync(new("salvageReceipt",operation));
    }

    private async void BagRefresh_Click(object sender,RoutedEventArgs e)
    {
        if(unconfirmed && MessageBox.Show(this,"结果未确认，请先核对游戏内背包。刷新不会重发分解请求，继续吗？",
            "核对背包",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await ReadBagAsync(new("salvageList"));
    }

    private async Task ReadBagAsync(JarAction action)
    {
        if(closing || busy)return;
        busy=true;
        ShowGear(null);
        Grades.Visibility=Visibility.Visible;
        UpdateSelection();
        BagHint.Foreground=(Brush)FindResource("MutedBrush");
        BagHint.Text=action.Action=="salvage"?"正在分解，请勿重复操作…":"正在核对角色和背包…";
        try
        {
            var reply=await client.DanjinAsync(ticket,action,lifetime.Token);
            if(closing)return;
            BagHint.Text=reply.Message;
            if(reply.State=="Ready" && action.Action=="salvageList")
            {
                unconfirmed=false;
                ShowGear(reply);
            }
            else if(reply.State=="Salvaged")
            {
                unconfirmed=false;
                BagCharacter.Text=$"{reply.Character}  ·  已分解 {reply.Debited} 件";
                BagHint.Foreground=(Brush)FindResource("SuccessBrush");
                NoGear.Visibility=Visibility.Collapsed;
                foreach(var reward in reply.Rewards??[])
                    Gear.Children.Add(new TextBlock {Text=$"{reward.Name}  ×  {reward.Count:N0}",Margin=new(0,6,0,6),
                        TextWrapping=TextWrapping.Wrap,Foreground=(Brush)FindResource("GoldBrush")});
            }
            else
            {
                if(reply.State=="Rejected" || action.Action=="salvage" && reply.State is "Stale" or "Offline")
                    unconfirmed=false;
                BagHint.Foreground=(Brush)FindResource("WarnBrush");
            }
        }
        catch(Exception)
        {
            if(closing)return;
            BagHint.Text=unconfirmed?"结果未确认，请查回执并核对背包。不会自动重试。":"连接失败，请刷新背包或重新登录。";
            BagHint.Foreground=(Brush)FindResource("WarnBrush");
        }
        finally {busy=false;if(!closing)UpdateButtons();}
    }

    private void VerifySalvage()
    {
        busy=false;
        SelectPage(true);
        ShowGear(new("Ready","","冒险家",Equipment:[],Protected:[new(12,"苍穹幕落拳套","增幅 +9")],Preview:new string('A',64)));
        UpdateSelection();
        if(Review.IsEnabled || protectedList?.IsExpanded!=true || NoGear.Visibility==Visibility.Visible)
            throw new InvalidOperationException("Protected gear must show reasons without allowing selection");
        ShowGear(new("Ready","","冒险家",Equipment:[new(9,1,"上衣",4,105),new(10,2,"长靴",6,100)],Preview:new string('A',64),
            AdditionalEquipment:[new(11,3,"捕梦者",4,95,"未净化"),new(14,4,"北极星的魅力",4,95,"兑换史诗")],
            Protected:[new(12,"苍穹幕落拳套","增幅 +9")]));
        UpdateSelection();
        if(Review.IsEnabled || choices.Count!=4)throw new InvalidOperationException("Unsafe initial selection");
        var epic=Grades.Children.OfType<CheckBox>().Single(b=>(int)b.Tag==4);
        epic.IsChecked=true;
        epic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        if(!Review.IsEnabled || !Selected().Select(x=>x.Slot).SequenceEqual(new ushort[]{9,11,14}))throw new InvalidOperationException("Incorrect grade filter");
        SetReview(true);
        if(choices.Count(c=>c.Box.Visibility==Visibility.Visible)!=3 || Gear.IsEnabled || protectedList?.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Invalid preview");
        SetReview(false);
        if(protectedList?.Visibility!=Visibility.Visible)throw new InvalidOperationException("Missing protection reasons");
        unconfirmed=true;
        UpdateSelection();
        if(Review.IsEnabled)throw new InvalidOperationException("Pending request replay");
        Measure(new Size(480,586));
        Arrange(new Rect(0,0,480,586));
        UpdateLayout();
    }
}
