using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed partial class SettingsWindow
    {
        private Control BuildAlertEditor()
        {
            var content = Stack();
            content.BackColor = Color.White;
            var metric = CreateCombo();
            metric.Width = 190;
            metric.AccessibleName = "越限指标";
            var ids = Metrics.Ids.Where(id => !Metrics.IsLimit(id)).ToArray();
            metric.Items.AddRange(ids.Select(id => (object)Metrics.Labels[Array.IndexOf(Metrics.Ids, id)]).ToArray());
            var direction = CreateCombo();
            direction.Width = 85;
            direction.AccessibleName = "越限方向";
            direction.Items.AddRange(new object[] { "高于", "低于" });
            var threshold = new NumericUpDown { Minimum = -1_000_000, Maximum = 1_000_000,
                DecimalPlaces = 3, Increment = 1, Width = 100, AccessibleName = "越限阈值" };
            var unit = new Label { AutoSize = true, ForeColor = Secondary, Margin = new Padding(5, 7, 0, 0) };
            var seconds = new NumericUpDown { Minimum = 1, Maximum = 600, Width = 80, AccessibleName = "持续秒数" };
            var list = new ListBox { Size = new Size(365, 135), AccessibleName = "已启用的越限规则" };
            string[] enabledIds = Array.Empty<string>();
            string Key() => ids[metric.SelectedIndex];
            void ShowRule()
            {
                string id = Key();
                unit.Text = Metrics.Unit(id);
                var rule = settings.Alerts.GetValueOrDefault(id) ?? new ThresholdRule(95, 10);
                direction.SelectedIndex = rule.Below ? 1 : 0;
                threshold.Value = (decimal)rule.Threshold;
                seconds.Value = rule.Seconds;
            }
            void RefreshRules()
            {
                enabledIds = ids.Where(settings.Alerts.ContainsKey).ToArray();
                list.Items.Clear();
                foreach (string id in enabledIds)
                {
                    var rule = settings.Alerts[id];
                    string name = Metrics.Labels[Array.IndexOf(Metrics.Ids, id)];
                    list.Items.Add($"{name}  {(rule.Below ? "<" : ">")} {rule.Threshold:0.###} {Metrics.Unit(id)}  ·  {rule.Seconds} 秒");
                }
            }
            metric.SelectedIndexChanged += (_, __) => { if (metric.SelectedIndex >= 0) ShowRule(); };
            list.SelectedIndexChanged += (_, __) =>
            {
                if (list.SelectedIndex >= 0) metric.SelectedIndex = Array.IndexOf(ids, enabledIds[list.SelectedIndex]);
            };
            metric.SelectedIndex = Array.IndexOf(ids, "diskLoad");
            RefreshRules();
            content.Controls.Add(Row("指标", metric));
            content.Controls.Add(Row("触发条件", direction, threshold, unit));
            content.Controls.Add(Row("持续秒数", seconds));
            content.Controls.Add(Row("规则", Button("启用 / 更新", () =>
            {
                settings.Alerts[Key()] = new ThresholdRule((double)threshold.Value, (int)seconds.Value, direction.SelectedIndex == 1);
                save();
                RefreshRules();
            }), Button("停用", () =>
            {
                if (!settings.Alerts.Remove(Key())) return;
                save();
                RefreshRules();
            })));
            content.Controls.Add(list);
            return content;
        }
    }
}
