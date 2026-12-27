using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

/// <summary>Something went wrong that the player can do something about. The message is shown as it is.</summary>
class Trouble : Exception { public Trouble(string what) : base(what) { } }

/// <summary>A JSON object, read without surprises.</summary>
class Bag
{
    readonly IDictionary<string, object> map;
    public Bag(object from) { map = from as IDictionary<string, object> ?? new Dictionary<string, object>(); }
    public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }; }
    public static Bag Parse(string text) { return new Bag(Json().DeserializeObject(text)); }
    object Raw(string key) { object found; return map.TryGetValue(key, out found) ? found : null; }
    public string Text(string key) { return Convert.ToString(Raw(key) ?? ""); }
    public long Number(string key) { object raw = Raw(key); return raw == null ? 0 : Convert.ToInt64(raw); }
    public Bag Get(string key) { return new Bag(Raw(key)); }
    public List<Bag> List(string key) { var all = Raw(key) as IEnumerable; return all == null || all is string ? new List<Bag>() : all.Cast<object>().Select(one => new Bag(one)).ToList(); }
}

/// <summary>Where one kind of Minecraft launcher keeps its things, and how it is started.</summary>
class Official
{
    public string Root, Exe, Arguments = "";
}

/// <summary>Everything the launcher does, without its window.</summary>
partial class Core
{
    // VERSION comes from build.py: publishing raises it by itself when the launcher has changed.
    const string PROFILE = "smeltio", FORMER = "minecraftio"; // what this was called in its first two updates
    static readonly string[] FOLDERS = { "mods", "config", "shaderpacks", "resourcepacks" };

    public readonly string Home, Game, Cache;
    readonly string source;
    public Bag Manifest;
    /// <summary>What is going on, and how far along it is from 0 to 1, or less than 0 when nobody can say.</summary>
    public Action<string, double> Report = delegate { };

    public Core()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Home = Moved(Path.GetFullPath(Environment.GetEnvironmentVariable("MIO_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Smeltio")));
        source = Environment.GetEnvironmentVariable("MIO_SOURCE") ?? "https://github.com/rebell0w/smeltio/releases/latest/download/manifest.json";
        Game = Path.Combine(Home, "game");
        Cache = Path.Combine(Home, "cache");
        Directory.CreateDirectory(Game);
        Directory.CreateDirectory(Cache);
    }

    /// <summary>Takes the folder from before the new name along, worlds and all. While the game has it open the old place is used once more.</summary>
    static string Moved(string home)
    {
        string old = Path.Combine(Path.GetDirectoryName(home), FORMER);
        if (Directory.Exists(home) || !Directory.Exists(old)) return home;
        try { Directory.Move(old, home); return home; }
        catch (IOException) { return old; }
        catch (UnauthorizedAccessException) { return old; }
    }

    string Own(string name) { return Path.Combine(Home, name); }

    // ---- the list of what everybody should have

    /// <summary>Gets the newest list. False when it could not be reached and the last one has to do.</summary>
    public bool Look()
    {
        string kept = Own("manifest.json");
        try
        {
            string text = Encoding.UTF8.GetString(Fetch(source));
            Bag fresh = Bag.Parse(text);
            if (fresh.Number("build") <= 0) throw new InvalidDataException("not a manifest");
            Write(kept, text);
            Manifest = fresh;
            return true;
        }
        catch (Exception) // no network, GitHub down, or a broken answer: play goes on with what is there
        {
            if (Manifest == null && File.Exists(kept)) Manifest = Bag.Parse(File.ReadAllText(kept));
            return false;
        }
    }

    Dictionary<string, string> Installed()
    {
        string file = Own("installed.json");
        return File.Exists(file) ? Bag.Json().Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) : new Dictionary<string, string>();
    }

    public bool Fresh { get { return !File.Exists(Own("installed.json")); } }

    /// <summary>A path from the list as a real one. Nothing may lead out of the few folders that are ours to fill.</summary>
    string Place(string path)
    {
        string full = Path.GetFullPath(Path.Combine(Game, path));
        if (!FOLDERS.Any(folder => full.StartsWith(Path.Combine(Game, folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new Trouble("The update names a file outside the game folder, so it was not installed.");
        return full;
    }

    /// <summary>What is not there as it should be. Files are only read through when asked to, to be quick at every start.</summary>
    List<Bag> Missing(bool read)
    {
        Dictionary<string, string> had = Installed();
        return Manifest.List("files").Where(file =>
        {
            string at = Place(file.Text("path")), sum;
            if (!File.Exists(at) || new FileInfo(at).Length != file.Number("size")) return true;
            return (read || !had.TryGetValue(file.Text("path"), out sum) || sum != file.Text("sha256")) && Sum(at) != file.Text("sha256");
        }).ToList();
    }

    /// <summary>Whether there is anything to do before playing.</summary>
    public bool Due(bool read)
    {
        var wanted = new HashSet<string>(Manifest.List("files").Select(file => file.Text("path")));
        return Missing(read).Count > 0 || Installed().Keys.Any(old => !wanted.Contains(old));
    }

    /// <summary>Downloads everything first and only then touches the game, so a lost connection leaves the old version whole.</summary>
    public void Update(bool read)
    {
        List<Bag> missing = Missing(read);
        long all = missing.Sum(file => file.Number("size")), before = 0;
        foreach (Bag file in missing)
        {
            Need(file, "Downloading version " + Manifest.Text("version"), before, all);
            before += file.Number("size");
        }
        Dictionary<string, string> had = Installed();
        var has = Manifest.List("files").ToDictionary(file => file.Text("path"), file => file.Text("sha256"));
        // Noted before anything changes, so that nothing is forgotten in the folder if this is cut short.
        Write(Own("installed.json"), Bag.Json().Serialize(had.Keys.Union(has.Keys).ToDictionary(path => path, path => "")));
        try
        {
            // Old ones first: two versions of one mod would stop the game from starting.
            foreach (string old in had.Keys.Where(old => !has.ContainsKey(old))) File.Delete(Place(old));
            foreach (Bag file in missing)
            {
                string at = Place(file.Text("path"));
                Directory.CreateDirectory(Path.GetDirectoryName(at));
                File.Copy(Cached(file), at, true);
            }
        }
        catch (IOException) { throw new Trouble("Close the game first, then press the button again."); }
        catch (UnauthorizedAccessException) { throw new Trouble("Close the game first, then press the button again."); }
        Write(Own("installed.json"), Bag.Json().Serialize(has));
        foreach (Bag file in missing) File.Delete(Cached(file));
    }

    // ---- this program

    /// <summary>Puts a newer launcher in the place of this one. True when it has been started and this one should go.</summary>
    public bool Renew(string me, string arguments)
    {
        Bag next = Manifest.Get("launcher");
        if (next.Number("version") <= VERSION) return false;
        string old = me + ".old";
        try
        {
            string fresh = Need(next, "Updating the launcher", 0, next.Number("size"));
            if (File.Exists(old)) File.Delete(old);
            File.Move(me, old); // Windows lets a running program be renamed, though not overwritten.
            try { File.Copy(fresh, me); }
            catch (Exception) { File.Delete(me); File.Move(old, me); throw; }
            Process.Start(new ProcessStartInfo(me, arguments) { UseShellExecute = false });
            return true;
        }
        catch (Exception) { return false; } // it can wait: the old one still works
    }

    // ---- Minecraft itself

    public static List<Official> Officials()
    {
        string test = Environment.GetEnvironmentVariable("MIO_MINECRAFT");
        if (test != null) return new List<Official> { new Official { Root = test } };
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        string store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe");
        string curse = Path.Combine(home, "curseforge", "minecraft", "Install");
        var found = new List<Official>();
        if (Directory.Exists(store)) found.Add(new Official { Root = root, Exe = "explorer.exe", Arguments = "shell:AppsFolder\\Microsoft.4297127D64EC6_8wekyb3d8bbwe!Minecraft" });
        string classic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Minecraft Launcher", "MinecraftLauncher.exe");
        if (File.Exists(classic)) found.Add(new Official { Root = root, Exe = classic });
        if (File.Exists(Path.Combine(curse, "minecraft.exe"))) found.Add(new Official { Root = curse, Exe = Path.Combine(curse, "minecraft.exe"), Arguments = "--workDir \"" + curse + "\"" });
        return found;
    }

    /// <summary>Makes sure the right NeoForge is there and that Minecraft's own launcher has an entry for this game.</summary>
    public Official Prepare(int memory)
    {
        Official official = Officials().FirstOrDefault();
        if (official == null) throw new Trouble("Minecraft's own launcher is not on this PC. Get it from minecraft.net/download, sign in once, then press the button again.");
        Directory.CreateDirectory(official.Root);
        string profiles = Path.Combine(official.Root, "launcher_profiles.json");
        if (!File.Exists(profiles)) Write(profiles, "{\"profiles\":{}}");
        string[] lists = new[] { profiles, Path.Combine(official.Root, "launcher_profiles_microsoft_store.json") }.Where(File.Exists).ToArray();
        string version = "neoforge-" + Manifest.Text("neoforge");
        if (!File.Exists(Path.Combine(official.Root, "versions", version, version + ".json")))
        {
            // The installer adds an entry of its own, without our mods, that is easily started by mistake. One that was there before is the player's.
            string[] clean = lists.Where(file => !Entries(Profiles(file)).ContainsKey("NeoForge")).ToArray();
            Neoforge(official.Root, version);
            foreach (string file in clean)
            {
                Dictionary<string, object> all = Profiles(file);
                if (Entries(all).Remove("NeoForge")) Write(file, Bag.Json().Serialize(all));
            }
        }
        foreach (string file in lists)
            Enter(file, version, memory, official.Exe != null && Process.GetProcesses().Any(one => one.ProcessName.Equals("Minecraft", StringComparison.OrdinalIgnoreCase) || one.ProcessName == "MinecraftLauncher"));
        Servers();
        return official;
    }

    void Neoforge(string root, string version)
    {
        string java = Java(root);
        Bag installer = Manifest.Get("installer");
        string jar = Need(installer, "Downloading NeoForge", 0, installer.Number("size"));
        Report("Installing NeoForge. This takes a minute or two", -1);
        // The installer goes by the name of its file in one place, and writes a log beside itself.
        string named = Path.Combine(Cache, "neoforge-installer.jar");
        File.Copy(jar, named, true);
        var run = new ProcessStartInfo(java, "-jar \"" + named + "\" --install-client \"" + root + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Cache, RedirectStandardOutput = true, RedirectStandardError = true };
        var said = new StringBuilder();
        using (Process process = new Process { StartInfo = run })
        {
            DataReceivedEventHandler hear = (from, line) => { lock (said) said.AppendLine(line.Data); };
            process.OutputDataReceived += hear;
            process.ErrorDataReceived += hear;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            File.WriteAllText(Own("neoforge.log"), said.ToString());
            if (process.ExitCode != 0 || !File.Exists(Path.Combine(root, "versions", version, version + ".json")))
                throw new Trouble("NeoForge could not be installed. Check your connection and try again. What happened is in " + Own("neoforge.log"));
        }
    }

    /// <summary>A Java 21: the one Minecraft brought along, or our own.</summary>
    string Java(string root)
    {
        string inside = Path.Combine("java-runtime-delta", "windows-x64", "java-runtime-delta", "bin", "java.exe");
        string own = Own("java");
        foreach (string there in new[] { Path.Combine(root, "runtime", inside), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages",
                "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime", inside) }) if (File.Exists(there)) return there;
        if (!File.Exists(Path.Combine(own, "ready")))
        {
            Bag java = Manifest.Get("java");
            string zip = Need(java, "Downloading Java", 0, java.Number("size"));
            Report("Unpacking Java", -1);
            if (Directory.Exists(own)) Directory.Delete(own, true);
            ZipFile.ExtractToDirectory(zip, own);
            File.WriteAllText(Path.Combine(own, "ready"), "");
            File.Delete(zip);
        }
        return Directory.GetFiles(own, "java.exe", SearchOption.AllDirectories).First();
    }

    /// <summary>The list of Minecraft's launcher, with everything else that is in the file.</summary>
    static Dictionary<string, object> Profiles(string file)
    {
        var all = Bag.Json().DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
        if (all == null) throw new Trouble("Minecraft's launcher has a broken list of profiles. Open it once, then try again.");
        if (!all.ContainsKey("profiles") || !(all["profiles"] is Dictionary<string, object>)) all["profiles"] = new Dictionary<string, object>();
        return all;
    }

    static Dictionary<string, object> Entries(Dictionary<string, object> all) { return (Dictionary<string, object>)all["profiles"]; }

    /// <summary>Our entry in Minecraft's launcher, as the one used last so that it is the one selected. All others stay as they are.</summary>
    void Enter(string file, string version, int memory, bool open)
    {
        Dictionary<string, object> all = Profiles(file);
        string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        string java = "-Xmx" + memory + "G -XX:+UseG1GC";
        Dictionary<string, object> profiles = Entries(all);
        object ours;
        Bag old = new Bag(profiles.TryGetValue(PROFILE, out ours) ? ours : null);
        if (open) // It writes its own list back when it closes, so a change made now would be lost.
        {
            if (old.Text("lastVersionId") == version && old.Text("gameDir") == Game && old.Text("javaArgs") == java) return;
            throw new Trouble("Close Minecraft's launcher first, then press the button again.");
        }
        profiles.Remove(FORMER);
        profiles[PROFILE] = new Dictionary<string, object> {
            { "name", "Smeltio" }, { "type", "custom" }, { "created", now }, { "lastUsed", now }, { "icon", "Furnace" },
            { "lastVersionId", version }, { "gameDir", Game }, { "javaArgs", java } };
        if (!File.Exists(file + ".before-smeltio")) File.Copy(file, file + ".before-smeltio");
        Write(file, Bag.Json().Serialize(all));
    }

    // ---- the server

    /// <summary>Puts the server in the multiplayer list, and its new address in the place of the old one when it has moved.</summary>
    void Servers()
    {
        string address = Manifest.Text("server"), near = Near(address);
        string file = Path.Combine(Game, "servers.dat"), noted = Own("server.txt");
        if (address == "") return;
        string old = File.Exists(noted) ? File.ReadAllText(noted) : "";
        // Once known to be the PC that hosts, it stays so while the server is off.
        if (Ping(address) == null && (old == near || Ping(near) != null)) address = near;
        byte[] entry = new byte[] { 8 }.Concat(Nbt("ip")).Concat(Nbt(address)).Concat(new byte[] { 8 }).Concat(Nbt("name")).Concat(Nbt("Smeltio")).Concat(new byte[] { 0 }).ToArray();
        byte[] head = new byte[] { 10, 0, 0, 9 }.Concat(Nbt("servers")).ToArray();
        if (!File.Exists(file)) File.WriteAllBytes(file, head.Concat(new byte[] { 10, 0, 0, 0, 1 }).Concat(entry).Concat(new byte[] { 0 }).ToArray());
        else if (old == "")
        {
            // The game was started before there was a server, and has written a list of its own: ours goes in front.
            byte[] all = File.ReadAllBytes(file);
            int at = head.Length;
            if (all.Length > at + 5 && all.Take(at).SequenceEqual(head) && !Encoding.UTF8.GetString(all).Contains(address))
            {
                int count = (all[at + 1] << 24 | all[at + 2] << 16 | all[at + 3] << 8 | all[at + 4]) + 1;
                File.WriteAllBytes(file, head.Concat(new byte[] { 10, (byte)(count >> 24), (byte)(count >> 16), (byte)(count >> 8), (byte)count }).Concat(entry).Concat(all.Skip(at + 5)).ToArray());
            }
        }
        else if (old != address)
        {
            // Texts carry their own length and nothing around them counts bytes, so one can be swapped for another.
            byte[] all = File.ReadAllBytes(file), was = Nbt("ip").Concat(Nbt(old)).ToArray(), now = Nbt("ip").Concat(Nbt(address)).ToArray();
            for (int i = 0; i + was.Length <= all.Length; i++)
                if (all.Skip(i).Take(was.Length).SequenceEqual(was))
                {
                    File.WriteAllBytes(file, all.Take(i).Concat(now).Concat(all.Skip(i + was.Length)).ToArray());
                    break;
                }
        }
        File.WriteAllText(noted, address);
    }

    static byte[] Nbt(string text)
    {
        byte[] raw = Encoding.UTF8.GetBytes(text);
        return new[] { (byte)(raw.Length >> 8), (byte)raw.Length }.Concat(raw).ToArray();
    }

    /// <summary>The same server seen from the PC it runs on: many routers do not let you reach your own address from inside.</summary>
    static string Near(string address) { return "localhost:" + (address.Contains(":") ? address.Split(':').Last() : "25565"); }

    /// <summary>How the server is, from wherever it can be reached. Null when it is off, or when there is none.</summary>
    public Bag State()
    {
        string address = Manifest == null ? "" : Manifest.Text("server");
        return address == "" ? null : Ping(address) ?? Ping(Near(address));
    }

    /// <summary>Asks a server how it is, the way the multiplayer list does. Null when it does not answer.</summary>
    static Bag Ping(string address)
    {
        string host = address;
        int port = 25565, colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address.Substring(colon + 1), out port)) host = address.Substring(0, colon); else port = 25565;
        try
        {
            using (var line = new TcpClient())
            {
                if (!line.ConnectAsync(host, port).Wait(4000)) return null;
                NetworkStream stream = line.GetStream();
                stream.ReadTimeout = stream.WriteTimeout = 4000;
                byte[] name = Encoding.UTF8.GetBytes(host);
                byte[] hello = new byte[] { 0 }.Concat(Var(767)).Concat(Var(name.Length)).Concat(name).Concat(new[] { (byte)(port >> 8), (byte)port, (byte)1 }).ToArray();
                byte[] both = Var(hello.Length).Concat(hello).Concat(new byte[] { 1, 0 }).ToArray();
                stream.Write(both, 0, both.Length);
                Read(stream);
                Read(stream);
                int size = Read(stream);
                if (size < 0 || size > 1 << 20) return null;
                var text = new byte[size];
                for (int got = 0, more; got < size; got += more) if ((more = stream.Read(text, got, size - got)) <= 0) return null;
                return Bag.Parse(Encoding.UTF8.GetString(text));
            }
        }
        catch (Exception) { return null; }
    }

    static byte[] Var(int value)
    {
        var all = new List<byte>();
        for (; value > 127; value >>= 7) all.Add((byte)(value & 127 | 128));
        all.Add((byte)value);
        return all.ToArray();
    }

    static int Read(Stream from)
    {
        int value = 0;
        for (int i = 0; i < 5; i++)
        {
            int one = from.ReadByte();
            if (one < 0) throw new EndOfStreamException();
            value |= (one & 127) << 7 * i;
            if (one < 128) return value;
        }
        throw new InvalidDataException();
    }

    // ---- files

    string Cached(Bag file) { return Path.Combine(Cache, file.Text("sha256")); }

    /// <summary>A download in the cache, whole and checked.</summary>
    string Need(Bag file, string what, long before, long all)
    {
        string sum = file.Text("sha256"), at = Cached(file);
        if (sum.Length != 64 || !sum.All(Uri.IsHexDigit)) throw new Trouble("The update is not complete. Try again in a few minutes.");
        if (File.Exists(at) && Sum(at) == sum) return at;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                string part = at + ".part";
                using (WebResponse answer = Ask(file.Text("url")).GetResponse())
                using (Stream from = answer.GetResponseStream())
                using (FileStream to = File.Create(part))
                {
                    var some = new byte[1 << 16];
                    long done = 0;
                    for (int got; (got = from.Read(some, 0, some.Length)) > 0;)
                    {
                        to.Write(some, 0, got);
                        done += got;
                        Report(what, all > 0 ? Math.Min(1, (before + done) / (double)all) : -1);
                    }
                }
                if (Sum(part) != sum) throw new InvalidDataException("wrong checksum");
                File.Delete(at);
                File.Move(part, at);
                return at;
            }
            catch (Exception problem)
            {
                if (attempt == 3) throw new Trouble("A download did not finish (" + problem.Message + ") Check your connection and try again.");
                Thread.Sleep(1500 * attempt);
            }
        }
    }

    static HttpWebRequest Ask(string url)
    {
        var address = new Uri(url);
        if (address.Scheme != "https" && !(address.IsLoopback && Environment.GetEnvironmentVariable("MIO_SOURCE") != null)) throw new InvalidDataException("not a safe address");
        var ask = (HttpWebRequest)WebRequest.Create(address);
        ask.UserAgent = "Smeltio/" + VERSION;
        ask.Timeout = 15000;
        ask.ReadWriteTimeout = 30000;
        return ask;
    }

    static byte[] Fetch(string url)
    {
        using (WebResponse answer = Ask(url).GetResponse())
        using (var all = new MemoryStream())
        {
            answer.GetResponseStream().CopyTo(all);
            return all.ToArray();
        }
    }

    static string Sum(string file)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream from = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            return BitConverter.ToString(sha.ComputeHash(from)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>All of it or none of it.</summary>
    static void Write(string file, string text)
    {
        File.WriteAllText(file + ".new", text, new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(file + ".new", file, null); else File.Move(file + ".new", file);
    }
}
