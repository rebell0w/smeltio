using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyTitle("Minecraftio")]
[assembly: AssemblyProduct("Minecraftio")]
[assembly: AssemblyCompany("rebel")]

static class App
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--headless")) return Headless(args);
        if (args.Length == 2 && args[0] == "--shots") { Screen.Shots(args[1]); return 0; }
        string me = Assembly.GetExecutingAssembly().Location;
        bool first;
        using (new Mutex(true, "MinecraftioLauncher", out first))
        {
            // The one that was replaced may still be on its way out.
            if (!first && !args.Contains("--updated")) return 0;
            try { File.Delete(me + ".old"); } catch (Exception) { }
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Run(new Screen(new Core(), me, args.Contains("--updated")).Window);
        }
        return 0;
    }

    /// <summary>All the steps without a window or the game, for tests.</summary>
    static int Headless(string[] args)
    {
        var core = new Core();
        bool all = args.Contains("--all");
        using (var log = new StreamWriter(System.IO.Path.Combine(core.Home, "headless.log")) { AutoFlush = true })
            try
            {
                log.WriteLine("reached " + core.Look() + " build " + core.Manifest.Number("build") + " launcher " + Core.VERSION + " due " + core.Due(all));
                if (!args.Contains("--updated") && core.Renew(Assembly.GetExecutingAssembly().Location, "--headless --updated")) { log.WriteLine("renewed"); return 0; }
                core.Update(all);
                log.WriteLine("updated, due " + core.Due(true));
                if (args.Contains("--prepare")) { core.Prepare(4); log.WriteLine("prepared"); }
                Bag server = core.State();
                log.WriteLine("server " + (server == null ? "silent" : server.Get("players").Number("online") + "/" + server.Get("players").Number("max")));
                return 0;
            }
            catch (Exception problem) { log.WriteLine("FAILED " + problem); return 1; }
    }
}

/// <summary>The window.</summary>
class Screen
{
    const int SEGMENTS = 32;
    /// <summary>Seconds from one rocket to the next.</summary>
    const double ROUND = 26;
    static readonly Brush LIT = Paint("#F2882F"), DARK = Paint("#26324A"), GOOD = Paint("#7FBF6A"), BAD = Paint("#7C8799");

    public readonly Window Window = new Window();
    readonly Grid root;
    readonly Core core;
    readonly string me;
    readonly bool updated;
    readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
    /// <summary>Everything that moves. It stands still while another window is in front, to leave the computer to the game.</summary>
    readonly Storyboard life = new Storyboard { Duration = Duration.Forever };
    int ticks;
    bool busy;

    static Brush Paint(string colour) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)); brush.Freeze(); return brush; }

    static Stream Inside(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

    /// <summary>In the size it is shown in, so that it stays sharp while it moves.</summary>
    static BitmapImage Picture(string name, double width)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = (int)Math.Round(width);
        image.StreamSource = Inside(name);
        image.EndInit();
        image.Freeze();
        return image;
    }

    T Find<T>(string name) where T : class { return root.FindName(name) as T; }

    public Screen(Core core, string me, bool updated)
    {
        this.core = core;
        this.me = me;
        this.updated = updated;
        root = (Grid)XamlReader.Load(Inside("Window.xaml"));
        // Smaller screens get all of it, only smaller.
        double fit = core == null ? 1 : Math.Min(1, Math.Min(SystemParameters.WorkArea.Width * .96 / root.Width, SystemParameters.WorkArea.Height * .96 / root.Height));
        double sharp = core == null ? 1.5 : fit * VisualTreeHelper.GetDpi(root).DpiScaleX;
        Find<Image>("works").Source = Picture("works.jpg", root.Width * sharp);
        foreach (string name in new[] { "rocket", "flame", "belt", "name" }) Find<Image>(name).Source = Picture(name + ".png", 0);
        Animate();
        var bar = Find<System.Windows.Controls.Primitives.UniformGrid>("Bar");
        for (int i = 0; i < SEGMENTS; i++) bar.Children.Add(new Rectangle { Margin = new Thickness(0, 0, 2, 0), Fill = DARK });
        Memory(Remembered());
        Server(null, false);
        if (core == null) return;

        Window.Title = "Minecraftio";
        Window.Content = new Viewbox { Child = root };
        Window.WindowStyle = WindowStyle.None;
        Window.ResizeMode = ResizeMode.CanMinimize;
        Window.Background = Brushes.Black;
        Window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Window.Width = root.Width * fit;
        Window.Height = root.Height * fit;
        Window.Icon = BitmapFrame.Create(Inside("icon.ico"));

        Find<Border>("Drag").MouseLeftButtonDown += delegate(object from, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) Window.DragMove(); };
        Find<Button>("Min").Click += delegate { Window.WindowState = WindowState.Minimized; };
        Find<Button>("Close").Click += delegate { Window.Close(); };
        Find<Button>("Options").Click += delegate { Border panel = Find<Border>("Panel"); panel.Visibility = panel.IsVisible ? Visibility.Collapsed : Visibility.Visible; };
        Find<Slider>("Memory").ValueChanged += delegate { Memory((int)Find<Slider>("Memory").Value); File.WriteAllText(MemoryFile(), "" + (int)Find<Slider>("Memory").Value); };
        Find<Button>("Folder").Click += delegate { Process.Start("explorer.exe", "\"" + core.Game + "\""); };
        Find<Button>("Repair").Click += async delegate { Find<Border>("Panel").Visibility = Visibility.Collapsed; await Work(false, true, true); };
        Find<Button>("Go").Click += async delegate { await Work(true, true); };
        // Shown while it works, so a word from whatever thread does the work comes back to this one.
        core.Report = (what, far) => Window.Dispatcher.BeginInvoke((Action)(() => { if (busy) Say(what, far < 0 ? "" : (int)(far * 100) + "%", far); }));
        // Not for people who have told Windows that they want no animations, nor where the processor would have to draw it all.
        if (SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 > 0)
        {
            Window.Activated += delegate { life.Resume(root); };
            Window.Deactivated += delegate { life.Pause(root); };
        }
        clock.Tick += async delegate
        {
            // Everybody who has it open hears of an update within five minutes.
            if (++ticks % 10 == 0 && !busy) await Work(false, false);
            await Ask();
        };
        Window.Loaded += async delegate { clock.Start(); await Work(false, false); await Ask(); };
    }

    // ---- what moves

    /// <summary>One value of one thing, there and back or round and round.</summary>
    void Move(UIElement what, string which, double from, double to, double seconds, double ahead, bool back)
    {
        var move = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { AutoReverse = back, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-ahead) };
        if (back) move.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
        Add(what, which, move);
    }

    /// <summary>How well it is seen, at even steps.</summary>
    void Fade(UIElement what, double seconds, double ahead, params double[] steps)
    {
        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-ahead) };
        for (int i = 0; i < steps.Length; i++) fade.KeyFrames.Add(new LinearDoubleKeyFrame(steps[i], KeyTime.FromPercent(i / (steps.Length - 1.0))));
        Add(what, "Opacity", fade);
    }

    /// <summary>What goes with the launch: pairs of a second in its round and the value then.</summary>
    void Launch(UIElement what, string which, params double[] pairs)
    {
        var move = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(ROUND), RepeatBehavior = RepeatBehavior.Forever };
        for (int i = 0; i < pairs.Length; i += 2) move.KeyFrames.Add(new LinearDoubleKeyFrame(pairs[i + 1], TimeSpan.FromSeconds(pairs[i])));
        Add(what, which, move);
    }

    void Add(UIElement what, string which, Timeline move)
    {
        Storyboard.SetTarget(move, what);
        Storyboard.SetTargetProperty(move, new PropertyPath(which));
        life.Children.Add(move);
    }

    /// <summary>One clump of smoke. Its middle is where it is put.</summary>
    Image Puff(Canvas where, ImageSource smoke, double x, double y, double size)
    {
        var puff = new Image { Source = smoke, Width = size, Height = size, Opacity = 0, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } } };
        Canvas.SetLeft(puff, x - size / 2);
        Canvas.SetTop(puff, y - size / 2);
        where.Children.Add(puff);
        return puff;
    }

    void Animate()
    {
        const string X = "RenderTransform.X", Y = "RenderTransform.Y", WIDE = "RenderTransform.Children[0].ScaleX", HIGH = "RenderTransform.Children[0].ScaleY", ASIDE = "RenderTransform.Children[1].X", UP = "RenderTransform.Children[1].Y";
        const double SITE = 779, SILO = 404, NOZZLE = 99.2, READY = 285, GO = 12.8;
        ImageSource smoke = Picture("puff.png", 0);
        var dice = new Random(7);

        // The rocket: it comes up out of the silo, waits, and goes.
        Func<double, double> height = t => READY - 500 * Math.Pow(Math.Max(0, t - GO) / 7.4, 2.2);
        var way = new List<double> { 0, 490, 1, 490, 8.5, READY, GO, READY };
        for (double t = GO + .2; t < GO + 7.6; t += .2) way.AddRange(new[] { t, height(t) });
        Canvas ship = Find<Canvas>("Ship");
        ship.RenderTransform = new TranslateTransform();
        Launch(ship, Y, way.ToArray());
        Image flame = Find<Image>("flame");
        flame.RenderTransform = new ScaleTransform();
        Launch(flame, "Opacity", 0, 0, 12, 0, 12.5, 1, ROUND, 1);
        Move(flame, "RenderTransform.ScaleY", .84, 1.1, .11, 0, true);
        Move(flame, "RenderTransform.ScaleX", .94, 1.06, .07, 0, true);
        Launch(Find<Ellipse>("blaze"), "Opacity", 0, 0, 12, 0, 12.7, .95, 14.5, .8, 17.5, 0);

        // The smoke it leaves: rolling away over the ground, then all along its way.
        Canvas behind = Find<Canvas>("Smoke");
        for (int i = 0; i < 34; i++)
        {
            double side = i % 2 * 2 - 1, from = 12.2 + i * .1, last = 3 + dice.NextDouble() * 2.5;
            Image puff = Puff(behind, smoke, SITE + side * dice.Next(18), SILO - 4 - dice.Next(14), 26);
            Launch(puff, WIDE, 0, .5, from, .5, from + last, 2.6);
            Launch(puff, HIGH, 0, .5, from, .5, from + last, 2.3);
            Launch(puff, ASIDE, 0, 0, from, 0, from + last * .4, side * (26 + dice.Next(40)), from + last, side * (50 + dice.Next(90)));
            Launch(puff, UP, 0, 0, from, 0, from + last * .4, -6, from + last, -26 - dice.Next(40));
            Launch(puff, "Opacity", 0, 0, from, 0, from + .2, .85, from + last * .5, .55, from + last, 0);
        }
        for (double t = GO + 1; t < GO + 7.2; t += .11)
        {
            double at = NOZZLE + height(t) + 62, last = 3 + dice.NextDouble() * 2;
            if (at < -20) break;
            if (at > SILO - 10) continue;
            Image puff = Puff(behind, smoke, SITE + dice.Next(-9, 10), at, 15);
            Launch(puff, WIDE, 0, .6, t, .6, t + last, 2.2);
            Launch(puff, HIGH, 0, .6, t, .6, t + last, 2.2);
            Launch(puff, ASIDE, 0, 0, t, 0, t + last, dice.Next(-34, 10));
            Launch(puff, "Opacity", 0, 0, t, 0, t + .15, .8, t + last * .4, .5, t + last, 0);
        }

        // Steam from the silo while it comes up.
        for (int i = 0; i < 22; i++)
        {
            double from = .6 + i * .36, last = 1.8 + dice.NextDouble();
            Image puff = Puff(behind, smoke, SITE + dice.Next(-30, 31), SILO + 2, 22);
            Launch(puff, WIDE, 0, .5, from, .5, from + last, 1.8);
            Launch(puff, HIGH, 0, .5, from, .5, from + last, 1.6);
            Launch(puff, ASIDE, 0, 0, from, 0, from + last, dice.Next(-30, 31));
            Launch(puff, UP, 0, 0, from, 0, from + last, -18 - dice.Next(24));
            Launch(puff, "Opacity", 0, 0, from, 0, from + .3, .8, from + last * .5, .5, from + last, 0);
        }

        // Every chimney smokes, those in the name too. Across, down, how far up, how large, how dark.
        foreach (double[] pipe in new[] { new[] { 777, 407, 120, 15, .75, 0 }, new[] { 908, 396, 110, 13, .7, 0 }, new[] { 832, 530, 150, 17, .9, 0 }, new[] { 122, 100, 96, 13, .8, 1 }, new[] { 487, 100, 96, 13, .8, 1 } })
            for (int i = 0; i < 7; i++)
            {
                double turn = 5.6, ahead = turn * i / 7 + dice.NextDouble() * .4;
                Image puff = Puff(pipe[5] == 1 ? Find<Canvas>("Letters") : behind, smoke, pipe[0], pipe[1], pipe[3]);
                Move(puff, WIDE, .6, 2, turn, ahead, false);
                Move(puff, HIGH, .6, 2, turn, ahead, false);
                Move(puff, UP, 0, -pipe[2], turn, ahead, false);
                Move(puff, ASIDE, 0, -14 - dice.Next(26), turn, ahead, false);
                Fade(puff, turn, ahead, 0, pipe[4], pipe[4] * .8, pipe[4] * .5, pipe[4] * .22, 0);
            }

        // The belt brings one round of goods after the other.
        Image belt = Find<Image>("belt");
        belt.RenderTransform = new TranslateTransform();
        Move(belt, X, -640, 0, 16, 0, false);

        Canvas embers = Find<Canvas>("Embers");
        for (int i = 0; i < 44; i++)
        {
            double size = new[] { 1.6, 2.0, 2.6, 3.2 }[dice.Next(4)], seconds = 9 + dice.NextDouble() * 9, ahead = dice.NextDouble() * seconds, bright = .4 + dice.NextDouble() * .5;
            var ember = new Rectangle { Width = size, Height = size, Fill = new SolidColorBrush(Color.FromRgb(255, (byte)dice.Next(150, 225), 110)), RenderTransform = new TranslateTransform() };
            ember.Fill.Freeze();
            Canvas.SetLeft(ember, 560 + dice.NextDouble() * 620);
            embers.Children.Add(ember);
            Move(ember, Y, 560, 120, seconds, ahead, false);
            Move(ember, X, -8 - dice.Next(16), 8 + dice.Next(16), 2 + dice.NextDouble() * 3, dice.NextDouble() * 5, true);
            Fade(ember, seconds, ahead, 0, bright, bright * .5, bright, bright * .4, 0);
        }
        Timeline.SetDesiredFrameRate(life, 30);
        life.Begin(root, true);
        life.Pause(root);
    }

    // ---- what it does

    /// <summary>Looks for updates and installs them, and starts the game when that is what was asked for. The first install waits for a click.</summary>
    async Task Work(bool play, bool asked, bool all = false)
    {
        if (busy) return;
        busy = true;
        Button go = Find<Button>("Go");
        go.IsEnabled = false;
        go.Content = "ONE MOMENT";
        if (asked || core.Manifest == null) Say("Looking for updates", "", -1);
        int memory = (int)Find<Slider>("Memory").Value;
        try
        {
            bool reached = await Task.Run(() => core.Look());
            if (core.Manifest == null) throw new Trouble("The update server cannot be reached. Check your connection and try again.");
            News(core.Manifest);
            if (!updated && await Task.Run(() => core.Renew(me, "--updated"))) { Window.Close(); return; }
            if (core.Fresh && !asked)
            {
                go.Content = "INSTALL";
                Say("Ready to install", "About " + (core.Manifest.List("files").Sum(file => file.Number("size")) >> 20) + " MB. You need your own Minecraft: Java Edition.", -2);
                return;
            }
            bool changed = await Task.Run(() => { if (!core.Due(all)) return false; core.Update(all); return true; });
            if (play)
            {
                Official official = await Task.Run(() => core.Prepare(memory));
                if (official.Exe != null) Process.Start(new ProcessStartInfo(official.Exe, official.Arguments) { UseShellExecute = true });
                Say("Press Play in the Minecraft window", "Minecraftio is already selected there.", -2);
            }
            else if (reached) Say(changed ? "Updated to version " + core.Manifest.Text("version") : "Ready to play", "Version " + core.Manifest.Text("version"), -2);
            else Say("Ready to play", "Updates cannot be reached right now, so this is the version you had.", -2);
            go.Content = "PLAY";
        }
        catch (Exception problem)
        {
            Say(problem is Trouble ? "That did not work" : "Something went wrong", problem.Message, -2);
            go.Content = core.Fresh ? "INSTALL" : "PLAY";
        }
        finally
        {
            busy = false;
            go.IsEnabled = true;
        }
    }

    async Task Ask()
    {
        Server(await Task.Run(() => core.State()), core.Manifest != null && core.Manifest.Text("server") != "");
    }

    // ---- what it shows

    /// <summary>Progress from 0 to 1, less than 0 for something without a measure, -2 for nothing going on.</summary>
    void Say(string what, string more, double far)
    {
        Find<TextBlock>("Status").Text = what;
        TextBlock detail = Find<TextBlock>("Detail");
        detail.Text = more;
        detail.Visibility = more == "" ? Visibility.Collapsed : Visibility.Visible;
        var bar = Find<System.Windows.Controls.Primitives.UniformGrid>("Bar");
        bar.Visibility = far >= 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < SEGMENTS; i++) ((Rectangle)bar.Children[i]).Fill = i < Math.Round(far * SEGMENTS) ? LIT : DARK;
    }

    void News(Bag manifest)
    {
        StackPanel news = Find<StackPanel>("News");
        news.Children.Clear();
        foreach (Bag one in manifest.List("news").Take(3))
        {
            news.Children.Add(new TextBlock { Text = "Version " + one.Text("version") + ", " + one.Text("date"), FontSize = 13, Foreground = Paint("#84DCCB"), Margin = new Thickness(0, 0, 0, 2) });
            news.Children.Add(new TextBlock { Text = one.Text("text"), FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxHeight = 62, TextTrimming = TextTrimming.WordEllipsis, Margin = new Thickness(0, 0, 0, 13) });
        }
        Find<TextBlock>("Version").Text = "Game " + manifest.Text("version") + ", launcher " + Core.VERSION;
    }

    void Server(Bag state, bool known)
    {
        // Nothing to say about a server while there is none.
        Find<StackPanel>("Where").Visibility = Find<TextBlock>("Players").Visibility = known || state != null ? Visibility.Visible : Visibility.Collapsed;
        Find<Rectangle>("Dot").Fill = state != null ? GOOD : BAD;
        Find<TextBlock>("Server").Text = state != null ? "Server online" : "Server offline";
        Bag players = state == null ? null : state.Get("players");
        Find<TextBlock>("Players").Text = state != null ? players.Number("online") + " of " + players.Number("max") + " players" : "You can still play alone";
    }

    string MemoryFile() { return System.IO.Path.Combine(core.Home, "memory.txt"); }

    int Remembered()
    {
        int kept;
        return core != null && File.Exists(MemoryFile()) && int.TryParse(File.ReadAllText(MemoryFile()), out kept) ? Math.Max(4, Math.Min(12, kept)) : 6;
    }

    void Memory(int much)
    {
        Find<Slider>("Memory").Value = much;
        Find<TextBlock>("MemoryText").Text = much + " GB";
    }

    // ---- pictures of it, for checking by eye

    public static void Shots(string folder)
    {
        Bag sample = Bag.Parse("{\"version\":\"0.10.1\",\"news\":[{\"version\":\"0.10.1\",\"date\":\"26 December\",\"text\":\"Work by hand, field kilns, a lookout that finds hives and ore, and three armed drones that follow you.\"}]}");
        Bag online = Bag.Parse("{\"players\":{\"online\":3,\"max\":20}}");
        for (int i = 0; i < 5; i++)
        {
            var screen = new Screen(null, null, true);
            Button go = screen.Find<Button>("Go");
            screen.News(sample);
            screen.Server(i == 1 || i == 3 ? online : null, i == 0);
            if (i == 0) { go.Content = "INSTALL"; screen.Say("Ready to install", "About 75 MB. You need your own Minecraft: Java Edition.", -2); }
            if (i == 1) { go.Content = "ONE MOMENT"; go.IsEnabled = false; screen.Say("Downloading version 0.10.1", "58%", .58); }
            if (i == 2) screen.Say("Ready to play", "Version 0.10.1", -2);
            if (i == 3) { screen.Say("Ready to play", "Version 0.10.1", -2); screen.Find<Border>("Panel").Visibility = Visibility.Visible; }
            if (i == 4) screen.Say("That did not work", "Minecraft's own launcher is not on this PC. Get it from minecraft.net/download, sign in once, then press the button again.", -2);
            screen.life.SeekAlignedToLastTick(screen.root, TimeSpan.FromSeconds(new[] { 10.5, 15.4, 17.2, 13.4, 3 }[i]), TimeSeekOrigin.BeginTime);
            screen.root.Measure(new Size(1180, 700));
            screen.root.Arrange(new Rect(0, 0, 1180, 700));
            screen.root.UpdateLayout();
            screen.root.Dispatcher.Invoke((Action)delegate { }, DispatcherPriority.ApplicationIdle);
            var picture = new RenderTargetBitmap(1770, 1050, 144, 144, PixelFormats.Pbgra32);
            picture.Render(screen.root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (FileStream to = File.Create(System.IO.Path.Combine(folder, "launcher_" + i + ".png"))) png.Save(to);
        }
    }
}
