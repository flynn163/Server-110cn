using System.Diagnostics;
using System.Net.Http;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DNF110.Danjin;

namespace DNF110.CloudLauncher;

public partial class JarWindow : Window
{
    private readonly Cloud110Client client;
    private readonly string ticket;
    private readonly CancellationTokenSource lifetime = new();
    private bool busy;
    private Guid last;
    private bool pending;
    private bool shown;
    private bool closing;
    private readonly bool standalone;

    private JarWindow(Launcher110Settings settings,string ticket,bool standalone)
    {
        this.ticket=ticket;
        this.standalone=standalone;
        client=new(settings.ServerUrl,settings.CertificateSha256);
        InitializeComponent();
        SelectPage(false);
        Closing += (_,e) =>
        {
            if (closing) return;
            e.Cancel=true;
            Dismiss();
        };
        Closed += (_,_) => { closing=true; keyTimer.Stop(); lifetime.Cancel(); client.Dispose(); };
        StateChanged += (_,_) =>
        {
            if (WindowState==WindowState.Minimized) shown=false;
            else if (WindowState==WindowState.Normal && !shown) Present();
        };
    }

    internal static void VerifyPanel()
    {
        var panel=new JarWindow(new Launcher110Settings(),"fixture",true);
        try
        {
            panel.Stacks.ItemsSource=new[] {new JarStack(65,490711263,2000,new string('A',64))};
            panel.Stacks.SelectedIndex=0;
            panel.Amount.Text="1000";
            if (!panel.Open.IsEnabled) throw new InvalidOperationException("Valid quantity rejected.");
            panel.Amount.Text="1001";
            if (panel.Open.IsEnabled) throw new InvalidOperationException("Excess quantity accepted.");
            panel.busy=true;
            panel.Amount.Text="10";
            if (panel.Open.IsEnabled) throw new InvalidOperationException("Duplicate button enabled.");
            panel.Rewards.ItemsSource=new[] {new JarReward(1,"契约",3,true)};
            panel.Measure(new Size(460,610));
            panel.Arrange(new Rect(0,0,460,610));
            panel.UpdateLayout();
            panel.VerifySalvage();
        }
        finally { panel.closing=true; panel.Close(); }
    }

    internal static JarWindow? Attach(uint pid,Launcher110Settings settings,string ticket,bool standalone)
    {
        Process game;
        try { game=Process.GetProcessById(checked((int)pid)); }
        catch(Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
        var panel=new JarWindow(settings,ticket,standalone);
        if (standalone)
        {
            panel.ShowActivated=false;
            panel.WindowState=WindowState.Minimized;
            panel.Show();
        }
        panel.WatchShortcut(pid);
        _=panel.WatchAsync(game);
        return panel;
    }

    private async Task WatchAsync(Process game)
    {
        using(game)
        {
            try { await game.WaitForExitAsync(lifetime.Token); }
            catch(OperationCanceledException) { return; }
            catch(Exception e) when (e is InvalidOperationException or Win32Exception) { }
            if (closing) return;
            closing=true;
            Close();
        }
    }

    internal void Present()
    {
        shown=true;
        ShowActivated=true;
        if (!IsVisible) Show();
        WindowState=WindowState.Normal;
        Activate();
        LoadPage();
    }

    private int Quantity() => Stacks?.SelectedItem is JarStack stack && int.TryParse(Amount?.Text,out int n)
        && n is >=1 and <=1000 && n<=stack.Count ? n : 0;

    private void UpdateButtons()
    {
        if (Open is null) return;
        int n=Quantity();
        Open.Content=n==0?"请选择土罐并输入有效数量":$"开启 {n:N0} 个";
        Open.IsEnabled=!busy && !pending && n>0;
        Stacks.IsEnabled=AmountPanel.IsEnabled=!busy && !pending;
        Refresh.IsEnabled=!busy;
        Lookup.IsEnabled=!busy && last!=Guid.Empty;
        if (Review!=null) UpdateSelection();
    }

    private void Stack_Changed(object sender,SelectionChangedEventArgs e) => UpdateButtons();
    private void Amount_Changed(object sender,TextChangedEventArgs e) => UpdateButtons();
    private void Preset_Click(object sender,RoutedEventArgs e)
    {
        if(Stacks.SelectedItem is JarStack row && sender is Button {Content:string text})
            Amount.Text=text=="最多"?Math.Min(1000u,row.Count).ToString():text;
    }

    private async void Refresh_Click(object sender,RoutedEventArgs e)
    {
        if (pending && MessageBox.Show(this,"上次结果未确认。请先核对游戏内背包，刷新只会读取新数量，不会重发上次操作。继续吗？",
            "核对背包",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        await RunAsync(new("list"));
    }

    private async void Lookup_Click(object sender,RoutedEventArgs e)
    {
        if(last!=Guid.Empty)await RunAsync(new("receipt",last));
    }

    private async void Open_Click(object sender,RoutedEventArgs e)
    {
        int n=Quantity();
        if(busy || pending || n==0 || Stacks.SelectedItem is not JarStack row)return;
        if(MessageBox.Show(this,$"{Character.Text}\n从第 {row.Slot} 格开启 {n:N0} 个土罐？\n背包空间不足时整批取消。",
            "确认开启",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        last=Guid.NewGuid();
        pending=true;
        Operation.Text=last.ToString("N");
        Summary.Text="等待本次回执";
        Empty.Visibility=Visibility.Visible;
        Rewards.ItemsSource=null;
        await RunAsync(new("open",last,row.Preview,n));
    }

    private async Task RunAsync(JarAction action)
    {
        if(busy || closing)return;
        busy=true;
        UpdateButtons();
        Hint.Foreground=(Brush)FindResource("MutedBrush");
        Hint.Text=action.Action switch { "open"=>"正在结算，请勿重复操作…", "receipt"=>"正在查询回执…", _=>"正在读取角色背包…" };
        try
        {
            var result=await client.DanjinAsync(ticket,action,lifetime.Token);
            if(closing)return;
            Stacks.ItemsSource=null;
            Hint.Text=result.Message;
            if(result.State=="Ready")
            {
                pending=false;
                Character.Text=result.Character;
                Stacks.ItemsSource=result.Stacks;
                if(Stacks.Items.Count>0)Stacks.SelectedIndex=0;
            }
            else if(result.State=="Opened")
            {
                pending=false;
                Character.Text=result.Character;
                Summary.Text=$"{result.Character}   ·   实扣 {result.Debited:N0} 个   ·   原格剩余 {result.Remaining:N0} 个";
                Rewards.ItemsSource=result.Rewards;
                Empty.Visibility=Visibility.Collapsed;
                Hint.Foreground=(Brush)FindResource("SuccessBrush");
                Hint.Text=result.Message+"。再次开启前请刷新背包。";
            }
            else
            {
                if(result.State=="Rejected" || action.Action=="open" && result.State is "Stale" or "Offline")
                {
                    pending=false;
                    Summary.Text="本次未扣除";
                }
                Hint.Foreground=(Brush)FindResource("WarnBrush");
            }
        }
        catch(Exception error)
        {
            if(closing)return;
            Stacks.ItemsSource=null;
            Hint.Foreground=(Brush)FindResource("WarnBrush");
            Hint.Text=pending?"结果未确认，请点击「查回执」或用下方编号核对。不会自动重开。":
                error is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Unauthorized}
                    ?"授权已过期，请重新登录游戏。":"连接失败，请稍后刷新。";
        }
        finally { busy=false; if(!closing)UpdateButtons(); }
    }
}
