using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Net;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;

[assembly:AssemblyTitle("Ferry")]
[assembly:AssemblyProduct("Ferry")]
[assembly:AssemblyDescription("Local file sharing from Windows to phones")]
[assembly:AssemblyVersion("2.1.0.0")]

namespace Ferry
{
    internal static class Program
    {
        internal static void LoadLibrary() {
            AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
                if (new AssemblyName(e.Name).Name!="QRCoder") return null;
                using(var stream=Assets.Stream("QRCoder.dll"))
                using(var buf=new MemoryStream()) {
                    stream.CopyTo(buf);
                    return Assembly.Load(buf.ToArray());
                }
            };
        }
        [STAThread]
        static void Main(string[] files)
        {
            LoadLibrary();
            try {
                var app=new Application();
                app.Run(new MainWindow(files));
            } catch(Exception ex) {
                MessageBox.Show("Ferry couldn't continue.\n\n"+(ex.InnerException??ex).Message,"Ferry",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
    }
    internal sealed class MainWindow:Window
    {
        internal readonly Grid root;
        readonly DispatcherTimer ticker;
        readonly List<Pick> files = new List<Pick>();
        internal DirectWifi wifi;
        internal Transfer server;
        internal bool isDirect=true, busy, first;
        bool closing, radioOff;
        int ticks;
        bool viewingTransfers, viewingDevices, fullScreen;
        WindowState beforeFull;
        string deviceKey;
        readonly Dictionary<string,TextBlock> deviceStats=new Dictionary<string,TextBlock>();
        string lastStarted, renderedIds;
        readonly Dictionary<string,TransferCard> cards=new Dictionary<string,TransferCard>();
        DateTime copiedUntil;
        T Part<T>(string name) where T:FrameworkElement => (T)root.FindName(name);
        void Show(string name,bool show) => Part<FrameworkElement>(name).Visibility=show?Visibility.Visible:Visibility.Collapsed;
        Button B(string name) => Part<Button>(name);
        TextBlock T(string name) => Part<TextBlock>(name);
        ComboBox Adapters => Part<ComboBox>("Networks");
        static SolidColorBrush ColorOf(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        void Alert(string text) => MessageBox.Show(this,text,"Ferry",MessageBoxButton.OK,MessageBoxImage.Information);
        public MainWindow(string[] args)
        {
            Title="Ferry";
            Background=ColorOf("#F3F6F5");
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            ResizeMode=ResizeMode.CanResize;
            var desktop=SystemParameters.WorkArea;
            Width=Math.Min(desktop.Width,972); Height=Math.Min(desktop.Height,704);
            MinHeight=Math.Min(480,desktop.Height); MinWidth=Math.Min(700,desktop.Width);
            using(var stream=Assets.Stream("main.xaml")) root=(Grid)XamlReader.Load(stream);
            var host=new Grid();
            host.Children.Add(root);
            Content=host;
            host.SizeChanged+=(s,e)=>Fit(e.NewSize.Width,e.NewSize.Height);
            B("Full").Click+=(s,e)=>ToggleFullScreen();
            B("DevicesTab").Click+=(s,e)=>{Tab(false,true); RefreshDevices();};
            B("Invite").Click+=(s,e)=>{if(server!=null) Stage(isDirect);};
            AllowDrop=true;
            PreviewKeyDown+=(s,e)=> {
                if(e.Key==System.Windows.Input.Key.F11 || (e.Key==System.Windows.Input.Key.Escape && fullScreen)) {
                    if(!e.IsRepeat) ToggleFullScreen();
                    e.Handled=true;
                    return;
                }
                if(e.Key==System.Windows.Input.Key.O && System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control) {
                    e.Handled=true;
                    Choose();
                }
            };
            B("Choose").ToolTip=B("Add").ToolTip="Choose files (Ctrl+O)";
            B("Choose").Click+=(s,e)=>Choose();
            B("Add").Click+=(s,e)=>Choose();
            B("Clear").Click+=(s,e)=>{files.Clear(); RenderFiles();};
            B("FilesTab").Click+=(s,e)=>Tab(false);
            B("TransfersTab").Click+=(s,e)=>Tab(true);
            Part<CheckBox>("SharedControls").Click+=(s,e)=>{
                if(server!=null) server.SharedControls=Part<CheckBox>("SharedControls").IsChecked==true;
            };
            B("Help").Click+=(s,e)=>Instructions();
            B("Direct").Click+=(s,e)=>Mode(true);
            B("Lan").Click+=(s,e)=>Mode(false);
            B("Refresh").Click+=(s,e)=>Refresh();
            B("WifiSettings").Click+=(s,e)=>OpenSettings();
            Adapters.SelectionChanged+=(s,e)=>UpdateButton();
            B("Start").Click+=async (s,e)=>await Begin();
            B("Stop").Click+=(s,e)=> {
                if (ConfirmStop()) End();
            };
            B("Next").Click+=(s,e)=> {
                if(server==null) return;
                if(first) Stage(false);
                else CopyLink();
            };
            B("Back").Click+=(s,e)=>Stage(true);
            DragOver+=(s,e)=> {
                bool ok=!busy && e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects=ok?DragDropEffects.Copy:DragDropEffects.None;
                if (ok) Highlight(true);
                e.Handled=true;
            };
            DragLeave+=(s,e)=>Highlight(false);
            Drop+=(s,e)=> {
                Highlight(false);
                if(!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) Add((string[])e.Data.GetData(DataFormats.FileDrop));
                e.Handled=true;
            };
            ticker=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(500) };
            ticker.Tick+=(s,e)=>Tick();
            Loaded+=(s,e)=> {
                Refresh();
                Mode(true);
                Add(args);
                ticker.Start();
            };
            Activated+=(s,e)=> { if(Editable && IsLoaded) { CheckRadio(); if(!isDirect) Refresh(); } };
            Closing+=(s,e)=> {
                if(!ConfirmStop()) {e.Cancel=true;return;}
                closing=true;
                ticker.Stop();
                Release();
            };
        }
        internal void Fit(double width,double height)
        {
            if(width<1 || height<1)return;
            double scale=Math.Min(width/900.0,height/616.0);
            if(scale>1)scale=Math.Min(1.35,1+(scale-1)*.4);
            root.LayoutTransform=new ScaleTransform(scale,scale);
            double edge=Math.Min(345,205+Math.Max(0,(height/scale-616)*.67));
            var frame=Part<Border>("QrFrame");
            frame.Width=frame.Height=Math.Round(edge)+6;
            var image=Part<Image>("QR");
            image.Width=image.Height=Math.Round(edge);
        }
        void ToggleFullScreen() {
            if(!fullScreen) {
                beforeFull=WindowState;
                if(WindowState!=WindowState.Normal) WindowState=WindowState.Normal;
                WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize;
                WindowState=WindowState.Maximized;
            } else {
                WindowState=WindowState.Normal;
                WindowStyle=WindowStyle.SingleBorderWindow; ResizeMode=ResizeMode.CanResize;
                WindowState=beforeFull;
            }
            fullScreen=!fullScreen;
            B("Full").Content=fullScreen?"Exit full screen":"Full screen";
        }
        bool Editable => server==null && !busy;
        void Highlight(bool hover) {
            Part<System.Windows.Shapes.Rectangle>("DropLine").Fill=ColorOf(hover?"#DDF8EC":"#F6FBF9");
        }
        void Instructions()
        {
            Alert("Direct Wi-Fi  ·  No router required\n\n"+
            "1. Turn on Wi-Fi on both devices. Windows Mobile hotspot should be off. Choose files and click Start sharing.\n\n"+
            "2. Scan the first code on your phone. Join the Ferry network and stay connected even if it says No Internet. You can also enter the displayed password in Settings → Wi-Fi.\n\n"+
            "3. Click Show files code. Scan the second code and open the link in Safari or Chrome. Tap a file or download the ZIP. Look in Downloads.\n\n"+
            "Same network  ·  One code\n\n"+
            "Connect both devices to the same trusted router. Select the PC connection, start sharing and scan the files code.\n\n"+
            "During sharing, add or remove files without rescanning. Use Transfers to pause, resume or cancel. Use Devices to invite another phone. Press F11 for full screen. Keep the browser tab open to resume a failed transfer.\n\n"+
            "If the page won't load, check that Windows Firewall allows Ferry on the network in use. Avoid guest Wi-Fi that blocks device connections.\n\n"+
            "Only share with people you trust. The link uses local HTTP. Anyone on this network with the link can download. Stop sharing when done. Ferry also stops after 20 idle minutes.");
        }
        void OpenSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi"){UseShellExecute=true}); }
            catch { Alert("Turn on Wi-Fi in Windows Settings → Network & internet → Wi-Fi."); }
        }
        void CheckRadio() {
            radioOff=Radio.IsOn()==false;

            UpdateButton();
        }
        void Refresh() {
            var prev=Adapters.SelectedItem as Link;
            var found=Link.Scan().Where(n=>!n.Virtual || n.Direct).ToList();
            Adapters.ItemsSource=found;
            Adapters.SelectedItem=found.FirstOrDefault(n=>n.IP.Equals(prev?.IP))??found.FirstOrDefault();
            Adapters.IsEnabled=found.Count>0 && !busy;
            UpdateButton();
        }
        internal void Mode(bool useDirect) {
            if(!Editable)return;
            isDirect=useDirect;
            foreach(string id in new[]{"Direct","Lan"}) {
                bool on=(id=="Direct")==isDirect;
                B(id).Foreground=ColorOf(on?"#123F3C":"#C2E2DC");
                B(id).Background=ColorOf(on?"#F2FCF8":"#092F31");
            }
            Show("DirectInfo",isDirect); Show("LanInfo",!isDirect);
            if(!isDirect) Refresh(); else CheckRadio();
            UpdateButton();
        }
        void UpdateButton()
        {
            bool haveFiles=files.Count>0, noNetwork=!isDirect&&Adapters.SelectedItem==null;
            B("Start").IsEnabled=Editable && haveFiles && !noNetwork;
            B("Start").Content=busy?"Starting…":(isDirect&&radioOff&&haveFiles?"Turn on Wi-Fi in Settings":"Start sharing");
            T("StartHint").Text=busy?"Preparing your local connection…":noNetwork?"Connect to a router and refresh.":isDirect&&radioOff?
                "Wi-Fi is off. No internet connection needed.":!haveFiles?"Choose files to get started.":"Keep this window open while sharing.";

            Show("WifiSettings",radioOff && !haveFiles);
        }
        void Choose()
        {
            if (busy) return;
            var picker=new OpenFileDialog {Multiselect=true,Title="Choose files to send",Filter="All files (*.*)|*.*",CheckFileExists=true};
            if(picker.ShowDialog(this)==true) Add(picker.FileNames);
        }
        internal void Add(IEnumerable<string> paths)
        {
            var seen=new HashSet<string>(files.Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
            if(busy) return;
            var skipped=new List<string>();
            var incoming=new List<Pick>();
            foreach(var path in paths) {
                try {
                    var f=new Pick(path);
                    if (seen.Add(f.Path)) incoming.Add(f);
                } catch(Exception e) { skipped.Add(e.Message); }
            }
            if(incoming.Count>0) {
                try {
                    server?.AddFiles(incoming);
                    files.AddRange(incoming);
                } catch(Exception ex) {
                    Alert("Couldn't add the selected files.\n\n"+ex.Message);
                    return;
                }
            }
            RenderFiles();
            if(incoming.Count>0 && server!=null) Part<ScrollViewer>("Scroll").ScrollToBottom();
            if(skipped.Count>0) Alert("Skipped "+skipped.Count+" item"+(skipped.Count==1?"":"s")+". "+skipped[0]);
        }
        internal void RenderFiles()
        {
            bool any=files.Count>0;
            Show("DropArea",!any);
            Show("Scroll",any);
            Show("Clear",any&&Editable);
            Show("Add",!busy && (any || server!=null));
            Show("Tabs",server!=null);
            Show("SharedControls",server!=null);
            if(server==null) Tab(false);
            T("FileTitle").Text=server==null?"Your files":"Sharing now";
            T("FileSub").Text=(any || server!=null)?files.Count+" file"+(files.Count==1?"":"s")+"   ·   "+Assets.Size(files.Sum(f=>f.Length)):"Choose what to send from this PC.";
            T("Privacy").Text=server!=null?"If prompted, allow Ferry on this network.":"Only files you select will be shared.";
            var stack=Part<StackPanel>("FileRows");
            stack.Children.Clear();
            foreach(var f in files) {
                var panel=new Grid { Height=70,Margin=new Thickness(0,0,9,0) };
                panel.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(58)});
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(44)});
                var tile=new Border {Width=46,Height=49,Background=ColorOf("#E0F6ED"),CornerRadius=new CornerRadius(10),
                    HorizontalAlignment=HorizontalAlignment.Left, Child=new TextBlock{Text=f.Extension,FontSize=12,FontWeight=FontWeights.Bold,
                    Foreground=ColorOf("#126957"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
                panel.Children.Add(tile);
                var details=new StackPanel {VerticalAlignment=VerticalAlignment.Center,ToolTip=f.Path};
                Grid.SetColumn(details,1);
                details.Children.Add(new TextBlock { Text=f.Name,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis });
                details.Children.Add(new TextBlock { Text=Assets.Size(f.Length),Margin=new Thickness(0,3,0,0),FontSize=13,Foreground=ColorOf("#58716E") });
                panel.Children.Add(details);
                if(!busy) {
                    var remove=new Button { Content="×", FontWeight=FontWeights.Normal, Padding=new Thickness(6,0,6,3), FontSize=22, Width=34, Height=34, ToolTip="Remove "+f.Name };
                    remove.Click+=(s,e)=>{
                        if(server!=null && !server.Remove(f,false)) {
                            if(MessageBox.Show(this,"This file is in an active download. Remove it and cancel downloads that include it?","Ferry",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
                            server?.Remove(f,true);
                        }
                        files.Remove(f); RenderFiles();
                    };
                    Grid.SetColumn(remove,2); panel.Children.Add(remove);
                }
                stack.Children.Add(new Border { Child=panel, BorderBrush=ColorOf("#E6EEEB"),BorderThickness=new Thickness(0,0,0,1) });
            }
            UpdateButton();
            RefreshJobs();
        }
        async System.Threading.Tasks.Task Begin()
        {
            if(!Editable || files.Count==0) return;
            if(isDirect) {
                CheckRadio();
                if(radioOff) {OpenSettings(); return;}
            }
            busy=true;
            foreach(var id in new[]{"Direct","Lan","Refresh"}) B(id).IsEnabled=false;
            Adapters.IsEnabled=false;
            RenderFiles();
            try {
                Link link;
                if(isDirect) {
                    wifi=new DirectWifi();
                    link=await wifi.Open();
                } else {
                    link=Adapters.SelectedItem as Link;
                    if(link==null || !link.Present()) throw new InvalidOperationException("The selected network is no longer connected. Refresh the network list and try again.");
                }
                if(closing) return;
                server=new Transfer(link,files);
                Show("Setup",false); Show("Live",true);
                Stage(isDirect);
            } catch(Exception ex) {
                Release();
                if(!closing) {
                    Show("Setup",true); Show("Live",false);
                    Alert("Sharing couldn't start.\n\n"+ex.Message+"\n\nMake sure Wi-Fi is on and the chosen files are available offline.");
                }
            } finally {
                busy=false;
                if(!closing) {
                    foreach(var id in new[]{"Direct","Lan","Refresh"}) B(id).IsEnabled=true;
                    Adapters.IsEnabled=Adapters.Items.Count>0;
                    RenderFiles();
                }
            }
        }
        static BitmapImage Code(string value)
        {
            using (var encoder=new QRCodeGenerator())
            using (var data=encoder.CreateQrCode(value,QRCodeGenerator.ECCLevel.M))
            using (var qr=new PngByteQRCode(data))
            using (var ms=new MemoryStream(qr.GetGraphic(5))) {
                var b=new BitmapImage();
                b.BeginInit();
                b.CacheOption=BitmapCacheOption.OnLoad;
                b.StreamSource=ms;
                b.EndInit(); b.Freeze(); return b;
            }
        }
        internal void Stage(bool join)
        {
            first=join;
            T("Step").Text=join?"STEP 1 OF 2":isDirect?"STEP 2 OF 2":"SAME NETWORK";
            T("ScanTitle").Text=join?"Join the Wi-Fi":"Get your files";
            var code=Code(join?wifi.JoinCode:server.Url);
            var image=Part<Image>("QR");
            image.Width=image.Height=Part<Border>("QrFrame").Width-6;
            image.Source=code;
            T("ScanHint").Text=join?"Scan with your phone and join\n"+wifi.Name+". Stay connected without internet.":
                "Scan with your phone, open the link in\nSafari or Chrome and tap a file.";
            T("Password").Text=join?"Password   "+wifi.Key:"Sharing stops after 20 idle minutes.";
            B("Next").Content=join?"Show files code":"Copy link";
            Show("Back",!join && isDirect);
            B("Next").ToolTip=join?null:server.Url;
            copiedUntil=DateTime.MinValue;
        }
        void CopyLink()
        {
            try { Clipboard.SetText(server.Url); B("Next").Content="Copied"; copiedUntil=DateTime.UtcNow.AddSeconds(2); }
            catch { Alert("Could not copy. The link is\n\n"+server.Url); }
        }
        void Tick()
        {
            ticks++;
            if(Editable && ticks%6==0 && isDirect && IsActive) CheckRadio();
            if(server==null) return;
            if(copiedUntil!=DateTime.MinValue && copiedUntil<DateTime.UtcNow && !first) {
                B("Next").Content="Copy link";
                copiedUntil=DateTime.MinValue;
            }
            if(ticks%5==0) {
                if(server.Active==0 && server.Idle>TotalIdle) {
                    End(); Alert("Sharing stopped after 20 minutes without activity."); return;
                }
                bool connected;
                try {connected=server.Healthy && (wifi==null || wifi.Running) && server.Network.Present();} catch {connected=false;}
                if(!connected) {
                    End(); Alert("Sharing stopped because the network changed. Check the connection and start again."); return;
                }
            }
            RefreshJobs();
        }
        void Tab(bool transfers, bool devices=false)
        {
            viewingTransfers=transfers && server!=null;
            viewingDevices=devices && server!=null;
            Show("DevicePane",viewingDevices);
            Show("FilePane",!viewingTransfers && !viewingDevices);
            Show("TransferPane",viewingTransfers);
            foreach(var name in new[]{"FilesTab","TransfersTab","DevicesTab"}) {
                bool on=name==(viewingDevices?"DevicesTab":viewingTransfers?"TransfersTab":"FilesTab");
                B(name).Background=on?Brushes.White:Brushes.Transparent;
                B(name).Foreground=ColorOf(on?"#0E604F":"#55736D");
            }
        }

        void RefreshDevices()
        {
            if(server==null)return;
            var peers=server.Devices();
            int count=peers.Count(p=>p.Online);
            B("DevicesTab").Content=count==0?"Devices":"Devices ("+count+")";
            if(!viewingDevices)return;
            var panel=Part<StackPanel>("Peers");
            string signature="peers:"+String.Join(",",peers.Select(p=>p.Address+p.Device+p.Online+p.Active+p.Paused));
            if(signature!=deviceKey) {
                deviceKey=signature;panel.Children.Clear();deviceStats.Clear();
                if(peers.Length==0)panel.Children.Add(new TextBlock{
                    Text="No devices yet. Open the files link on a phone to see it here.", TextWrapping=TextWrapping.Wrap,
                    Foreground=ColorOf("#55736D"),Margin=new Thickness(0,26,8,6)});
                foreach(var p in peers) {
                    var group=new StackPanel();
                    var line=new DockPanel();
                    var tag=new TextBlock{Text=p.Online?"Connected":"Inactive",FontSize=13,Foreground=ColorOf(p.Online?"#116D55":"#647672")};
                    DockPanel.SetDock(tag,Dock.Right); line.Children.Add(tag);
                    line.Children.Add(new TextBlock {Text=p.Device+"   ·   "+p.Address,FontWeight=FontWeights.SemiBold});
                    group.Children.Add(line);
                    var stat=new TextBlock{FontSize=13, Margin=new Thickness(0,6,0,1), Foreground=ColorOf("#486760")};
                    deviceStats[p.Address]=stat;group.Children.Add(stat);
                    if(p.Active>0) {
                        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,9,0,0)};
                        bool resume=p.Paused==p.Active;
                        var toggle=new Button{Content=resume?"Resume all":"Pause all",Background=ColorOf("#E0F6ED")};
                        var cancel=new Button{Content="Cancel all",Background=ColorOf("#FCEDEB"),Foreground=ColorOf("#9E3633"),Margin=new Thickness(8,0,0,0)};
                        toggle.Click+=(s,e)=>{server?.ManageDevice(p.Address,resume?"resume":"pause");RefreshJobs();};
                        cancel.Click+=(s,e)=>{
                            if(MessageBox.Show(this,"Cancel all downloads to "+p.Address+"?","Ferry",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes)
                                server?.ManageDevice(p.Address,"cancel");
                            RefreshJobs();
                        };
                        buttons.Children.Add(toggle);buttons.Children.Add(cancel);group.Children.Add(buttons);
                    }
                    panel.Children.Add(new Border{Child=group,Padding=new Thickness(0,10,8,12),BorderThickness=new Thickness(0,0,0,1),BorderBrush=ColorOf("#DDEAE6")});
                }
            }
            foreach(var p in peers) deviceStats[p.Address].Text=p.Active==0?(p.Online?"Ready to download":"Last seen "+p.Last.ToLocalTime().ToShortTimeString()):
                p.Active+" active   ·   "+(p.Paused==p.Active?"Paused":Assets.Size(p.Rate)+"/s");
        }
        internal void RefreshJobs()
        {
            if(server==null) return;
            RefreshDevices();
            var jobs=server.Progress();
            int active=jobs.Count(j=>j.live);
            B("TransfersTab").Content=active>0?"Transfers  ("+active+")":"Transfers";
            Show("JobEmpty",jobs.Length==0);
            string newest=jobs.FirstOrDefault()?.id;
            bool newJob=newest!=null && !cards.ContainsKey(newest) && newest!=lastStarted;
            if(newJob) {
                lastStarted=newest;
                if(!viewingDevices)Tab(true);
                Part<ScrollViewer>("JobScroll").ScrollToTop();
            }
            string ids=String.Join(".",jobs.Select(j=>j.id));
            if(ids!=renderedIds) {
                renderedIds=ids;
                var host=Part<StackPanel>("Jobs");
                host.Children.Clear();
                foreach(string old in cards.Keys.Where(k=>!jobs.Any(j=>j.id==k)).ToList()) cards.Remove(old);
                foreach(var j in jobs) {
                    if(!cards.ContainsKey(j.id)) {
                        var jobId=j.id;
                        cards[j.id]=new TransferCard(op=> {
                            server?.Change(jobId,op);
                            RefreshJobs();
                        });
                    }
                    host.Children.Add(cards[j.id]);
                }
            }
            foreach(var j in jobs) cards[j.id].Update(j);
            if(active>0) {
                long rate=jobs.Sum(j=>j.rate);
                string line=jobs.All(j=>j.state!="Sending")?"Paused":Assets.Size(rate)+"/s";
                T("Privacy").Text=active+" active   ·   "+line+"   ·   "+Assets.Size(server.Bytes)+" sent";
            } else if(jobs.Length>0) T("Privacy").Text=server.Completed+" completed   ·   "+Assets.Size(server.Bytes)+" transferred";
            else if(server.Opened) T("Privacy").Text="Files page opened  ·  Ready for downloads";
        }

        sealed class TransferCard : Border
        {
            readonly TextBlock title=new TextBlock{FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            readonly TextBlock status=new TextBlock{FontWeight=FontWeights.SemiBold,FontSize=14,Margin=new Thickness(7,0,0,0)};
            readonly TextBlock peer=new TextBlock{FontSize=12,Foreground=ColorOf("#5B7471"),Margin=new Thickness(0,3,0,0)};
            readonly TextBlock amount=new TextBlock{FontSize=13,Foreground=ColorOf("#526E6C"),TextTrimming=TextTrimming.CharacterEllipsis};
            readonly TextBlock timing=new TextBlock{FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,0,0),Foreground=ColorOf("#176C58")};
            readonly Border fill=new Border{CornerRadius=new CornerRadius(4),Background=ColorOf("#168263"),HorizontalAlignment=HorizontalAlignment.Left};
            readonly Border track=new Border{CornerRadius=new CornerRadius(4),Background=ColorOf("#E2EDE9"),Height=7,Margin=new Thickness(0,9,0,9)};
            readonly Button hold=new Button{FontSize=13,Padding=new Thickness(11,8,11,8),Background=ColorOf("#E0F6ED"),VerticalAlignment=VerticalAlignment.Center};
            readonly Button cancel=new Button{Content="Cancel",FontSize=13,Padding=new Thickness(11,8,11,8),Margin=new Thickness(6,0,0,0),Foreground=ColorOf("#9E3633"),Background=ColorOf("#FCEDEB"),VerticalAlignment=VerticalAlignment.Center};
            bool paused, retry;
            int percent;
            public TransferCard(Action<string> change)
            {
                Padding=new Thickness(1,12,6,13);
                Margin=new Thickness(0,0,5,0);
                BorderThickness=new Thickness(0,0,0,1); BorderBrush=ColorOf("#DDEAE6");
                var panel=new StackPanel();
                var top=new DockPanel();
                DockPanel.SetDock(status,Dock.Right); top.Children.Add(status); top.Children.Add(title);
                panel.Children.Add(top); panel.Children.Add(peer);
                track.Child=fill; track.SizeChanged+=(s,e)=>fill.Width=Math.Round(track.ActualWidth*percent/100);
                panel.Children.Add(track);
                var bottom=new DockPanel{LastChildFill=true};
                DockPanel.SetDock(cancel,Dock.Right); DockPanel.SetDock(hold,Dock.Right);
                bottom.Children.Add(cancel); bottom.Children.Add(hold);
                var left=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                left.Children.Add(amount); left.Children.Add(timing);
                bottom.Children.Add(left); panel.Children.Add(bottom);
                hold.Click+=(s,e)=>change(retry?"retry":paused?"resume":"pause");
                cancel.Click+=(s,e)=>change("cancel");
                Child=panel;
            }
            internal void Update(ProgressInfo j)
            {
                paused=j.state=="Paused"; retry=j.canRetry; percent=j.percent;
                title.Text=j.name; title.ToolTip=j.name;
                peer.Text=j.peer;
                status.Text=j.live?(paused?"Paused · ":"")+j.percent+"%":j.state;
                status.Foreground=j.state=="Sending" || j.state=="Sent"?ColorOf("#126D59"):ColorOf("#965027");
                track.Visibility=hold.Visibility=cancel.Visibility=timing.Visibility=j.live?Visibility.Visible:Visibility.Collapsed;
                fill.Width=Math.Round(track.ActualWidth*percent/100);
                hold.Visibility=j.live || retry ? Visibility.Visible:Visibility.Collapsed;
                hold.Content=retry?(j.retry==null?"Resume":"Retry sent"):paused?"Resume":"Pause";
                hold.ToolTip=retry?"Ask the original phone tab to continue when it reconnects.":null;
                amount.Text=j.amount;
                if(!j.live) {peer.Text=j.peer+"   ·   "+j.amount; amount.Visibility=Visibility.Collapsed;}
                timing.Text=paused?"Resume within 5 minutes":j.speed==""?"Sending…":j.speed+(j.remaining==""?"":"  ·  "+j.remaining);
            }
        }
        static readonly TimeSpan TotalIdle=TimeSpan.FromMinutes(20);
        bool ConfirmStop() => server==null || server.Active==0 ||
            MessageBox.Show(this,"A download is in progress. Stop it and end sharing?","Ferry",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
        void Release() {
            try { server?.Dispose(); } finally { server=null; wifi?.Dispose(); wifi=null; }
            lastStarted=renderedIds=deviceKey=null;
            deviceStats.Clear(); Part<StackPanel>("Peers").Children.Clear();
            cards.Clear();
            Part<StackPanel>("Jobs").Children.Clear();
            Part<CheckBox>("SharedControls").IsChecked=false;
            Tab(false);
        }
        internal void End() {
            Release();
            Part<Image>("QR").Source=null;
            T("Password").Text="";
            T("ScanHint").Text="";
            B("Next").ToolTip=null;
            Show("Setup",true);Show("Live",false);
            Mode(isDirect);RenderFiles();
        }
    }
}
