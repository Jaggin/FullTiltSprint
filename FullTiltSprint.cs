// Full Tilt Sprint（满推冲刺）：左摇杆推到底 = 按住键盘 Lshift，松开就放开（影之刃零，手柄自动冲刺）。
// 独立小程序，不进游戏进程。读 XInput 左摇杆，用 SendInput 按 Lshift；只在游戏窗口在前台时按。
// 用法 1（推荐）：Steam 启动选项填  "<路径>\FullTiltSprint.exe" %command%  ，随游戏启动，游戏退出后自己退出。
// 用法 2：游戏开之前双击运行；游戏退出后自己退出（5 分钟内没等到游戏也会退出）。
// 用系统自带的 .NET Framework 4.8 csc.exe 编译（只支持 C# 5），见 tools/build.ps1。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class FullTiltSprint
{
    const string Version = "1.0.0";

    // 门槛沿用旧 mod PBZAutoSprint（v2~v5.1），12-12 测试版实测和数据对得上（docs/01）：
    // 幅度 >= 0.95 并保持 0.25 秒按下，< 0.85 松开。幅度不分方向。
    const double PressAt = 0.95;
    const double HoldSec = 0.25;
    const double ReleaseBelow = 0.85;

    // 一次“推”的汇总范围（只用于日志）：幅度到 0.5 开始，回到 0.3 以下结束
    const double PushStart = 0.5;
    const double PushEnd = 0.3;

    const int PollMs = 5;
    const string GameProcess = "PBZ";        // platform\steam\PBZ.exe（游戏目录里还有一个 steam\PBZ.exe）
    const double GameGoneSec = 3;            // 游戏进程全部消失这么久才算退出
    const double WaitGameSec = 300;          // 双击运行时，最多等游戏这么久
    const ushort ScanLShift = 0x2A;

    // ---------- Win32 ----------
    [StructLayout(LayoutKind.Sequential)]
    struct XGamepad { public ushort Buttons; public byte LT; public byte RT; public short LX; public short LY; public short RX; public short RY; }
    [StructLayout(LayoutKind.Sequential)]
    struct XState { public uint Packet; public XGamepad Pad; }

    [StructLayout(LayoutKind.Sequential)]
    struct KeybdInput { public ushort Vk; public ushort Scan; public uint Flags; public uint Time; public IntPtr ExtraInfo; }
    // x64 上 INPUT 是 40 字节（联合体里最大的是 MOUSEINPUT），这里只用键盘那一支
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeybdInput Ki; }
    const uint InputKeyboard = 1, KeyUp = 0x0002, ScanCode = 0x0008;

    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint index, out XState state);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    // ---------- 状态 ----------
    static StreamWriter log;
    static readonly object logLock = new object();
    static readonly Stopwatch clock = new Stopwatch();

    static bool want;                 // 按规则摇杆算“推到底”
    static double aboveSince = -1;
    static bool pressed;              // 我们是否按着 Lshift
    static double pressedAt;
    static int pressCount, sendFailures;
    static bool lostForeground;       // 推到底期间因为切出游戏放开过

    static readonly Dictionary<int, string> gamePids = new Dictionary<int, string>(); // 进程号 → 路径

    class Push { public double Start, Peak, PeakAngle, FirstFull = -1, PressAt = -1, MinWhileWant = 9; public int Dips; public bool BelowFull; }
    static Push push;
    static int pushCount;

    static string F(double v) { return v.ToString("0.000", CultureInfo.InvariantCulture); }
    static string T(double t) { return "[" + t.ToString("0.000", CultureInfo.InvariantCulture) + "]"; }
    static void Log(string s)
    {
        lock (logLock) { if (log != null) try { log.WriteLine(s); } catch { } }
    }
    static double Now() { return clock.Elapsed.TotalSeconds; }
    static double Norm(short raw) { return raw >= 0 ? raw / 32767.0 : raw / 32768.0; }

    static int Main(string[] args)
    {
        // 1. 先启动游戏：这之前不做任何可能出错的事，免得 mod 出问题把游戏也拦住
        Process child = null;
        Exception launchError = null;
        if (args.Length > 0)
        {
            try
            {
                var psi = new ProcessStartInfo(args[0], JoinArgs(args, 1));
                psi.UseShellExecute = false;
                string dir = Path.GetDirectoryName(args[0]);
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                child = Process.Start(psi);
            }
            catch (Exception e) { launchError = e; }
        }

        // 2. 只允许一份在跑，免得两份一起按键
        bool first;
        var mutex = new Mutex(true, "Local\\FullTiltSprint", out first);
        if (!first) return 1;

        clock.Start();
        try
        {
            // 日志写在 exe 同一个文件夹，每局覆盖，只留最近一局
            log = new StreamWriter(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FullTiltSprint.log"), false, new UTF8Encoding(false));
            log.AutoFlush = true;
        }
        catch { log = null; }

        Log("Full Tilt Sprint " + Version + " 启动 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        Log("规则：幅度 >= " + F(PressAt) + " 保持 " + F(HoldSec) + "s 按住 Lshift，< " + F(ReleaseBelow) + " 放开；只在游戏（" + GameProcess + "）在前台时按");
        if (args.Length > 0)
        {
            Log("Steam 启动模式，命令行：" + args[0] + " " + JoinArgs(args, 1));
            if (child != null) Log("已启动游戏，进程号 " + child.Id);
            else Log("启动游戏失败：" + launchError);
        }
        else Log("双击运行模式，等待游戏");

        AppDomain.CurrentDomain.ProcessExit += delegate { Release("程序被结束"); };
        timeBeginPeriod(1);
        try { Run(child); }
        catch (Exception e) { Log(T(Now()) + " 异常：" + e); }
        finally
        {
            Release("程序结束");
            timeEndPeriod(1);
            double t = Now();
            if (push != null) EndPush(t);
            Log(T(t) + " 结束。按住 Lshift " + pressCount + " 次，SendInput 失败 " + sendFailures + " 次，推摇杆 " + pushCount + " 次");
            lock (logLock) { if (log != null) { log.Flush(); log.Dispose(); log = null; } }
            mutex.ReleaseMutex();
        }
        return 0;
    }

    static string JoinArgs(string[] args, int from)
    {
        var sb = new StringBuilder();
        for (int i = from; i < args.Length; i++)
        {
            if (sb.Length > 0) sb.Append(' ');
            string a = args[i];
            if (a.Length == 0 || a.IndexOf(' ') >= 0 || a.IndexOf('\t') >= 0) sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
            else sb.Append(a);
        }
        return sb.ToString();
    }

    // ---------- 游戏进程 ----------
    static void UpdateGameProcesses(double t)
    {
        var seen = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName(GameProcess))
        {
            using (p)
            {
                seen.Add(p.Id);
                if (!gamePids.ContainsKey(p.Id))
                {
                    string path;
                    try { path = p.MainModule.FileName; } catch (Exception e) { path = "（读不到路径：" + e.Message + "）"; }
                    gamePids[p.Id] = path;
                    Log(T(t) + " 游戏进程出现 " + p.Id + " " + path);
                }
            }
        }
        var gone = new List<int>();
        foreach (int pid in gamePids.Keys) if (!seen.Contains(pid)) gone.Add(pid);
        foreach (int pid in gone) { Log(T(t) + " 游戏进程消失 " + pid + " " + gamePids[pid]); gamePids.Remove(pid); }
    }

    static bool GameInForeground()
    {
        uint pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return gamePids.ContainsKey((int)pid);
    }

    // ---------- 按键 ----------
    static bool Send(bool down)
    {
        var inp = new Input[1];
        inp[0].Type = InputKeyboard;
        inp[0].Ki.Scan = ScanLShift;
        inp[0].Ki.Flags = ScanCode | (down ? 0 : KeyUp);
        uint n = SendInput(1, inp, Marshal.SizeOf(typeof(Input)));
        if (n == 1) return true;
        sendFailures++;
        Log(T(Now()) + " SendInput 失败（" + (down ? "按下" : "放开") + "）：" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        return false;
    }

    static void Press(string why)
    {
        if (pressed) return;
        if (!Send(true)) return;
        pressed = true;
        pressedAt = Now();
        pressCount++;
        Log(T(pressedAt) + " 按住 Lshift（" + why + "）");
    }

    static void Release(string why)
    {
        if (!pressed) return;
        pressed = false; // 先改状态：就算发送失败也不反复重试，失败会记日志
        Send(false);
        double t = Now();
        Log(T(t) + " 放开 Lshift（" + why + "），按住了 " + F(t - pressedAt) + "s");
    }

    // ---------- 主循环 ----------
    static void Run(Process child)
    {
        int slot = -1;
        double nextScan = 0, nextProc = 0, lastGameAt = 0;
        bool gameSeen = false;

        while (true)
        {
            double t = Now();

            // 游戏进程：每秒查一次
            if (t >= nextProc)
            {
                nextProc = t + 1;
                UpdateGameProcesses(t);
                if (gamePids.Count > 0) { gameSeen = true; lastGameAt = t; }
                bool childAlive = false;
                if (child != null) { try { childAlive = !child.HasExited; } catch { } }
                if (gameSeen && gamePids.Count == 0 && !childAlive && t - lastGameAt >= GameGoneSec) { Log(T(t) + " 游戏已退出"); return; }
                if (!gameSeen && !childAlive && t >= WaitGameSec) { Log(T(t) + " " + WaitGameSec + " 秒内没有等到游戏，退出"); return; }
            }

            // 手柄
            XState s;
            if (slot < 0)
            {
                if (t >= nextScan)
                {
                    nextScan = t + 1; // XInput 查空槽很慢，没连接时每秒扫一次
                    for (uint i = 0; i < 4; i++)
                        if (XInputGetState(i, out s) == 0) { slot = (int)i; Log(T(t) + " 手柄已连接（XInput 槽 " + i + "）"); break; }
                }
                if (slot < 0) { Thread.Sleep(50); continue; }
            }
            if (XInputGetState((uint)slot, out s) != 0)
            {
                Log(T(t) + " 手柄断开（XInput 槽 " + slot + "）");
                slot = -1;
                want = false;
                aboveSince = -1;
                if (push != null) EndPush(t);
                Release("手柄断开");
                continue;
            }

            double x = Norm(s.Pad.LX), y = Norm(s.Pad.LY);
            double mag = Math.Sqrt(x * x + y * y);

            // 规则
            if (!want)
            {
                if (mag >= PressAt)
                {
                    if (aboveSince < 0) aboveSince = t;
                    if (t - aboveSince >= HoldSec) want = true;
                }
                else aboveSince = -1;
            }
            else if (mag < ReleaseBelow) { want = false; aboveSince = -1; }

            // 按键：推到底并且游戏在前台才按
            bool fg = GameInForeground();
            if (want && fg) Press(lostForeground ? "游戏回到前台" : "推到底");
            else if (pressed) { lostForeground = want; Release(want ? "游戏不在前台" : "摇杆松开"); }
            if (!want) lostForeground = false;

            Track(t, x, y, mag);
            Thread.Sleep(PollMs);
        }
    }

    // ---------- 日志里的“推”汇总 ----------
    static void Track(double t, double x, double y, double mag)
    {
        if (push == null)
        {
            if (mag < PushStart) return;
            push = new Push();
            push.Start = t;
            pushCount++;
        }
        if (mag > push.Peak)
        {
            push.Peak = mag;
            double ang = Math.Atan2(y, x) * 180 / Math.PI;
            push.PeakAngle = ang < 0 ? ang + 360 : ang;
        }
        if (mag >= PressAt && push.FirstFull < 0) push.FirstFull = t;
        if (want)
        {
            if (push.PressAt < 0) push.PressAt = t;
            if (mag < push.MinWhileWant) push.MinWhileWant = mag;
            if (mag < PressAt) push.BelowFull = true;
            else if (push.BelowFull) { push.BelowFull = false; push.Dips++; }
        }
        if (mag < PushEnd) EndPush(t);
    }

    static void EndPush(double t)
    {
        Push p = push;
        push = null;
        var sb = new StringBuilder();
        sb.Append(T(t)).Append(" 推#").Append(pushCount)
          .Append(" 时长=").Append(F(t - p.Start))
          .Append(" 峰值=").Append(F(p.Peak)).Append("@").Append(p.PeakAngle.ToString("0"))
          .Append(" 到0.95用时=").Append(p.FirstFull < 0 ? "未到" : F(p.FirstFull - p.Start))
          .Append(" 推到底=").Append(p.PressAt < 0 ? "否" : "推后" + F(p.PressAt - p.Start) + "s");
        if (p.PressAt >= 0) sb.Append(" 期间最低=").Append(F(p.MinWhileWant)).Append(" 跌破0.95又回来=").Append(p.Dips);
        Log(sb.ToString());
    }
}
