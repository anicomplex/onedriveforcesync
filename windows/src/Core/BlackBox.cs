using System;
using System.Collections.Generic;
using System.Linq;

namespace OneDriveForceSync.Core;

/// <summary>What the recorder saw at one moment. Written only when something changed.</summary>
public sealed class BoxState : IEquatable<BoxState>
{
    public bool Running { get; set; }
    public bool Online { get; set; }
    public bool Metered { get; set; }
    public bool Saver { get; set; }
    /// <summary>The delete brake keeps OneDrive stopped on purpose.</summary>
    public bool Held { get; set; }

    public bool Equals(BoxState? o) => o != null && Running == o.Running && Online == o.Online && Metered == o.Metered && Saver == o.Saver && Held == o.Held;
    public override bool Equals(object? o) => Equals(o as BoxState);
    public override int GetHashCode() => (Running ? 1 : 0) | (Online ? 2 : 0) | (Metered ? 4 : 0) | (Saver ? 8 : 0) | (Held ? 16 : 0);
}

public sealed class BoxRecord
{
    public DateTime Time { get; set; }
    /// <summary>state | end (recorder stopped) | sleep | wake | crash | hang | op (this tool did something) | boot</summary>
    public string Kind { get; set; } = "";
    public BoxState? State { get; set; }
    public string? Text { get; set; }
}

public sealed class BoxSpan
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    /// <summary>ok | off | held | saver | metered | offline | sleep | unknown</summary>
    public string State { get; set; } = "";
}

public sealed class BoxStory
{
    public DateTime From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>off | held | saver | metered | offline | sleep | crash</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool Ongoing => To == null;
}

public sealed class BoxTimeline
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public List<BoxSpan> Spans { get; } = new();
    public List<BoxStory> Stories { get; } = new();
    public List<BoxRecord> Marks { get; } = new();
    /// <summary>Minutes per state inside the window.</summary>
    public Dictionary<string, double> Minutes { get; } = new();
    public double KnownMinutes { get; set; }
}

/// <summary>Turns the raw records into "why was nothing syncing last night".</summary>
public static class BlackBox
{
    static readonly TimeSpan MinStory = TimeSpan.FromSeconds(60);
    static readonly TimeSpan Near = TimeSpan.FromMinutes(2);

    /// <summary>The one reason that matters most when several apply.</summary>
    public static string StateOf(BoxState s) =>
        s.Held ? "held" : !s.Running ? "off" : !s.Online ? "offline" : s.Saver ? "saver" : s.Metered ? "metered" : "ok";

    /// <param name="ongoing">The recorder is running right now, so the last state still holds.</param>
    public static BoxTimeline Build(IEnumerable<BoxRecord> records, DateTime from, DateTime to, bool ongoing)
    {
        var t = new BoxTimeline { From = from, To = to };
        var all = records.Where(r => r.Time <= to).OrderBy(r => r.Time).ToList();
        var spans = new List<BoxSpan>();
        var state = "unknown";
        var asleep = false;
        var since = from;
        BoxState? last = null;

        void Switch(DateTime at, string next)
        {
            if (next == state) return;
            if (at > since)
            {
                if (at > from) spans.Add(new BoxSpan { From = since < from ? from : since, To = at, State = state });
                since = at;
            }
            state = next;
        }

        foreach (var r in all)
        {
            switch (r.Kind)
            {
                case "state":
                    last = r.State;
                    asleep = false;
                    Switch(r.Time, StateOf(r.State!));
                    break;
                case "end": last = null; if (!asleep) Switch(r.Time, "unknown"); break;
                case "sleep": asleep = true; Switch(r.Time, "sleep"); break;
                // Until the next state record arrives (within seconds) the state from before the sleep is the best guess.
                case "wake" when asleep: asleep = false; Switch(r.Time, last == null ? "unknown" : StateOf(last)); break;
                case "boot": asleep = false; last = null; Switch(r.Time, "unknown"); break;
            }
        }
        var open = ongoing && last != null && !asleep;
        Switch(to, "\0");
        spans.RemoveAll(s => s.To <= s.From);
        CloseGaps(spans);
        t.Spans.AddRange(spans);
        foreach (var s in spans)
        {
            t.Minutes[s.State] = (t.Minutes.TryGetValue(s.State, out var m) ? m : 0) + (s.To - s.From).TotalMinutes;
            if (s.State != "unknown") t.KnownMinutes += (s.To - s.From).TotalMinutes;
        }

        var events = all.Where(r => r.Kind is "crash" or "hang" or "op" && r.Time >= from).ToList();
        t.Marks.AddRange(events);
        BuildStories(t, spans, events, open, to);
        return t;
    }

    /// <summary>A gap of seconds (waking up, restarting the tool) is not "no record": the state before it carries on.</summary>
    static void CloseGaps(List<BoxSpan> spans)
    {
        for (var i = 1; i < spans.Count; i++)
        {
            var s = spans[i];
            var bridge = s.State == "unknown" && i + 1 < spans.Count && s.To - s.From < Near && spans[i - 1].State != "unknown";
            if (!bridge && s.State != spans[i - 1].State) continue;
            spans[i - 1].To = s.To;
            spans.RemoveAt(i--);
        }
    }

    static void BuildStories(BoxTimeline t, List<BoxSpan> spans, List<BoxRecord> events, bool open, DateTime to)
    {
        var used = new HashSet<BoxRecord>();
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            if (s.State is "ok" or "unknown") continue;
            var ongoing = open && i == spans.Count - 1 && s.To >= to;
            var length = s.To - s.From;
            var crash = s.State == "off" ? events.LastOrDefault(e => e.Kind is "crash" or "hang" && (e.Time - s.From).Duration() < Near) : null;
            var op = s.State == "off" ? events.LastOrDefault(e => e.Kind == "op" && e.Time <= s.From + TimeSpan.FromSeconds(10) && s.From - e.Time < Near) : null;
            if (crash == null && !ongoing && length < MinStory) continue;
            if (op != null && crash == null && length < Near) continue; // an ordinary restart by this tool
            if (crash != null) used.Add(crash);
            var next = i + 1 < spans.Count ? spans[i + 1].State : null;
            var story = new BoxStory { From = s.From, To = ongoing ? null : s.To, Kind = crash != null ? "crash" : s.State };
            story.Title = crash != null ? (crash.Kind == "hang" ? "OneDrive 卡死后退出" : "OneDrive 崩溃") : s.State switch
            {
                "off" => op != null ? "OneDrive 停止（由本工具操作）" : "OneDrive 退出了",
                "held" => "误删刹车停下了 OneDrive",
                "offline" => "断网",
                "saver" => "进入节电模式",
                "metered" => "使用按流量计费的网络",
                "sleep" => "电脑睡眠或关机",
                _ => s.State,
            };
            var why = crash != null ? crash.Text ?? "Windows 记录了这次错误" : s.State switch
            {
                "off" => op != null ? op.Text ?? "" : "没有崩溃记录，可能是手动退出、更新或注销",
                "held" => "等你确认那批删除是不是你做的",
                "offline" => "没有网络，无法同步",
                "saver" => "OneDrive 默认在节电模式下暂停同步",
                "metered" => "OneDrive 默认在这种网络下暂停同步",
                "sleep" => "这段时间不会同步",
                _ => "",
            };
            var after = ongoing ? $"已持续 {Span(length)}" : next switch
            {
                null or "unknown" => $"至少 {Span(length)}，之后没有记录",
                "ok" => $"{Span(length)}后恢复",
                _ => $"持续 {Span(length)}",
            };
            story.Detail = string.Join(" · ", new[] { why, after }.Where(x => x.Length > 0));
            t.Stories.Add(story);
        }
        foreach (var e in events.Where(e => e.Kind is "crash" or "hang" && !used.Contains(e)))
            t.Stories.Add(new BoxStory { From = e.Time, To = e.Time, Kind = "crash", Title = e.Kind == "hang" ? "OneDrive 停止响应" : "OneDrive 崩溃", Detail = e.Text ?? "Windows 记录了这次错误" });
        t.Stories.Sort((a, b) => b.From.CompareTo(a.From));
    }

    public static string Span(TimeSpan s)
    {
        if (s.TotalMinutes < 1) return $"{Math.Max(1, (int)s.TotalSeconds)} 秒";
        if (s.TotalHours < 1) return $"{(int)s.TotalMinutes} 分钟";
        if (s.TotalDays < 1) return s.Minutes == 0 ? $"{(int)s.TotalHours} 小时" : $"{(int)s.TotalHours} 小时 {s.Minutes} 分";
        return s.Hours == 0 ? $"{(int)s.TotalDays} 天" : $"{(int)s.TotalDays} 天 {s.Hours} 小时";
    }
}
