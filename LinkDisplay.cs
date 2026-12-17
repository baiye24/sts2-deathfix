using System;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using Metric = RitsuDeathCompat.NetworkTiming.Metric;

namespace RitsuDeathCompat;

// No input subscription and no active process callback. Only build UI when
// requested, with the run node as owner so leaving the run removes it.
internal sealed class LinkDisplay
{
    private Label? label;
    private Tween? expiry;
    private bool unavailable;

    internal void Update(int number, string route, string relay, int ping, float heartbeat,
        in Metric jitter, in Metric queue, int pendingBytes, string cause)
    {
        if (unavailable) return;
        try
        {
            if (!Input.IsPhysicalKeyPressed(Key.F8))
            {
                if (GodotObject.IsInstanceValid(label)) label!.Hide();
                return;
            }
            var run = NRun.Instance;
            if (run == null || !run.IsInsideTree()) return;
            if (!GodotObject.IsInstanceValid(label) || label!.GetParent() != run)
            {
                label = new Label
                {
                    Position = new Vector2(20, 86 + 30 * (number - 1)),
                    ZIndex = 4000,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    FocusMode = Control.FocusModeEnum.None,
                    LabelSettings = new LabelSettings
                    {
                        FontSize = 17, FontColor = Colors.White,
                        OutlineColor = Colors.Black, OutlineSize = 6
                    }
                };
                run.AddChild(label);
                expiry = null;
            }
            string path = route switch
            {
                "SDR" => "中继 " + relay, "relayed" => "中继 未知节点",
                "non-relayed" => "非中继", "loopback" => "本机回环", _ => "线路未知"
            };
            label.Text = $"P{number}   {path}   Steam {Ms(ping)}   心跳 {Ms(heartbeat)}   " +
                $"抖动 {Ms(jitter.Count > 0 ? jitter.Average : -1)}   " +
                $"发送峰值 {Ms(queue.Count > 0 ? queue.Peak : -1)} / " +
                $"{(pendingBytes < 0 ? "--" : pendingBytes.ToString())} B   ·   {cause}";
            label.Show();
            // Expire even if the peer stops sending packets altogether.
            if (GodotObject.IsInstanceValid(expiry) && expiry!.IsValid()) expiry.Kill();
            expiry = label.CreateTween();
            expiry.TweenInterval(1.8);
            expiry.TweenCallback(Callable.From(label.Hide));
        }
        catch (Exception ex)
        {
            unavailable = true;
            MegaCrit.Sts2.Core.Logging.Log.Warn("[RitsuDeathCompat.Net] F8 display unavailable. " + ex.GetType().Name);
        }
    }

    private static string Ms(double value) => value < 0 ? "--" : $"{value:F0} ms";
}
