using System.Diagnostics;
using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace SamsungInfoReader;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

record SamPort(string Com, string Name, string Pid);

class MainForm : Form
{
    readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false };
    readonly TextBox log = new() { Dock = DockStyle.Bottom, Height = 150, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9) };
    readonly Button btnRead = new() { Text = "Read Info", Width = 110 };
    readonly Button btnCopy = new() { Text = "Copy", Width = 70 };
    readonly Button btnCustom = new() { Text = "Run extra_commands.txt", Width = 160 };
    readonly Label status = new() { AutoSize = true, Padding = new Padding(10, 6, 0, 0) };

    // Ye commands kabhi nahi chalenge (phone ki state badal sakte hain)
    static readonly string[] Deny = { "SWATD", "ACTIVATE", "FRP", "RESET", "FACTORY", "UNLOCK", "REBOOT",
        "CFUN=1,1", "CFUN=0", "FORMAT", "WIPE", "ERASE", "CPIN=", "CLCK", "CPWD", "IMEI=", "NVM", "FLASH" };

    public MainForm()
    {
        Text = "Samsung Device Info Reader";
        Width = 820; Height = 640;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6) };
        top.Controls.AddRange(new Control[] { btnRead, btnCopy, btnCustom, status });
        Controls.Add(grid); Controls.Add(log); Controls.Add(top);
        grid.Columns.Add("k", "Field"); grid.Columns.Add("v", "Value");
        btnRead.Click += async (_, _) => await ReadAll(false);
        btnCustom.Click += async (_, _) => await ReadAll(true);
        btnCopy.Click += (_, _) =>
        {
            var s = string.Join("\r\n", grid.Rows.Cast<DataGridViewRow>().Select(r => $"{r.Cells[0].Value}: {r.Cells[1].Value}"));
            if (s.Length > 0) Clipboard.SetText(s);
        };
    }

    void Log(string s) { if (InvokeRequired) { Invoke(() => Log(s)); return; } log.AppendText(s + "\r\n"); }
    void Add(string k, string v) { if (InvokeRequired) { Invoke(() => Add(k, v)); return; } grid.Rows.Add(k, v); }

    async Task ReadAll(bool extra)
    {
        btnRead.Enabled = btnCustom.Enabled = false;
        grid.Rows.Clear(); log.Clear(); status.Text = "Reading...";
        try { await Task.Run(() => Work(extra)); }
        catch (Exception ex) { Log("ERROR: " + ex.Message); }
        status.Text = "Done";
        btnRead.Enabled = btnCustom.Enabled = true;
    }

    void Work(bool extra)
    {
        var ports = FindPorts();
        if (ports.Count == 0) Log("Koi Samsung COM port nahi mila (driver install hai? USB mode check karo).");
        foreach (var p in ports) { Log($"Port: {p.Com} | {p.Name} | PID {p.Pid}"); }

        // Download mode detect
        foreach (var p in ports.Where(x => x.Pid == "685D"))
            Add("Mode", $"DOWNLOAD MODE ({p.Com}) - Odin parser is version mein nahi hai");

        // Modem port par AT
        foreach (var p in ports.Where(x => x.Name.Contains("Modem", StringComparison.OrdinalIgnoreCase)))
        {
            Add("Modem port", p.Com);
            if (!extra)
            {
                var dev = At(p.Com, "AT+DEVCONINFO");
                Log(dev);
                foreach (Match m in Regex.Matches(dev, @"(\w+)\(([^)]*)\)"))
                    Add("DEVCONINFO " + m.Groups[1].Value, m.Groups[2].Value);
                Add("IMSI (AT+CIMI)", Clean(At(p.Com, "AT+CIMI")));
                Add("SIM ICCID (AT+CCID)", Clean(At(p.Com, "AT+CCID")));
                Add("SIM Number (AT+CNUM)", Clean(At(p.Com, "AT+CNUM"), "SIM mein number stored nahi hai"));
            }
            else RunExtra(p.Com);
            break; // pehla modem port kaafi hai
        }

        if (!extra) ReadAdb();
    }

    void RunExtra(string com)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "extra_commands.txt");
        if (!File.Exists(path)) { Log("extra_commands.txt nahi mili"); return; }
        foreach (var raw in File.ReadAllLines(path))
        {
            var c = raw.Trim();
            if (c.Length == 0 || c.StartsWith("#")) continue;
            var bad = Deny.FirstOrDefault(d => c.Contains(d, StringComparison.OrdinalIgnoreCase));
            if (bad != null) { Add(c, $"BLOCKED (safety: '{bad}')"); continue; }
            Add(c, Clean(At(com, c)));
        }
    }

    void ReadAdb()
    {
        var adb = File.Exists(Path.Combine(AppContext.BaseDirectory, "adb.exe")) ? Path.Combine(AppContext.BaseDirectory, "adb.exe") : "adb";
        var devs = Run(adb, "devices");
        if (devs == null || !Regex.IsMatch(devs, @"\n\S+\s+device")) { Log("ADB: koi authorized device nahi (USB debugging ON?)"); return; }
        (string label, string prop)[] props = {
            ("Model","ro.product.model"), ("PDA / Build","ro.build.PDA"), ("Display ID","ro.build.display.id"),
            ("CSC","ro.csc.sales_code"), ("Android","ro.build.version.release"),
            ("Security Patch","ro.build.version.security_patch"), ("Bootloader","ro.bootloader"),
            ("Flash locked (OEM)","ro.boot.flash.locked"), ("Verified boot","ro.boot.verifiedbootstate"),
            ("VBMeta state","ro.boot.vbmeta.device_state"), ("Warranty bit","ro.boot.warranty_bit"),
            ("KG state","ro.boot.kg_state"), ("EM status","ro.boot.em.status"),
            ("Serial","ro.serialno"), ("Baseband","gsm.version.baseband") };
        foreach (var (l, p) in props) Add("ADB " + l, Clean(Run(adb, $"shell getprop {p}") ?? "", "(empty)"));
    }

    static string Clean(string s, string empty = "(no reply)")
    {
        s = Regex.Replace(s ?? "", @"\b(OK|ERROR)\b|\+\w+:", "").Trim();
        return s.Length == 0 ? empty : s;
    }

    static List<SamPort> FindPorts()
    {
        var list = new List<SamPort>();
        using var s = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
        foreach (ManagementObject o in s.Get())
        {
            string name = o["Name"]?.ToString() ?? "", id = o["DeviceID"]?.ToString() ?? "";
            if (!id.Contains("VID_04E8", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(name, @"\((COM\d+)\)");
            var pid = Regex.Match(id, @"PID_([0-9A-Fa-f]{4})").Groups[1].Value.ToUpper();
            if (m.Success) list.Add(new SamPort(m.Groups[1].Value, name, pid));
        }
        return list;
    }

    static string At(string port, string cmd, int timeoutMs = 3000)
    {
        try
        {
            using var sp = new SerialPort(port, 115200) { ReadTimeout = timeoutMs, WriteTimeout = timeoutMs };
            sp.Open(); sp.DiscardInBuffer();
            sp.Write(cmd + "\r");
            var sw = Stopwatch.StartNew(); var resp = "";
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                resp += sp.ReadExisting();
                if (resp.Contains("OK") || resp.Contains("ERROR")) break;
                Thread.Sleep(50);
            }
            return resp.Trim();
        }
        catch (Exception ex) { return "ERROR: " + ex.Message; }
    }

    static string? Run(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true,
                UseShellExecute = false, CreateNoWindow = true });
            var o = p!.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return o.Trim();
        }
        catch { return null; }
    }
}
