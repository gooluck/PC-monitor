using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Monitoring
{
    internal sealed partial class SettingsWindow
    {
        private sealed record DeviceChoice(string Key, string Label)
        {
            public override string ToString() => Label;
        }

        private readonly ComboBox gpuChoice = new() { Width = 248, DropDownWidth = 340,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "监控显卡" };
        private readonly ComboBox monitorChoice = new() { Width = 225, DropDownWidth = 300,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "帧率目标显示器",
            AccessibleDescription = "自动模式跟随浮窗落点，手动选择时固定帧率来源" };
        private readonly Label currentGpuName = new() { AutoSize = true, ForeColor = Secondary, Margin = new Padding(5, 7, 0, 0) };
        private GpuAdapter[] listedGpus;
        private string listedGpuSelection;

        private Control GpuSelectorRow()
        {
            gpuChoice.SelectedIndexChanged += (_, __) =>
            {
                if (updating || gpuChoice.SelectedItem is not DeviceChoice choice || settings.Gpu == choice.Key) return;
                settings.Gpu = choice.Key;
                save();
            };
            UpdateGpuChoices(Array.Empty<GpuAdapter>(), null);
            return Row("监控显卡", gpuChoice, currentGpuName);
        }

        public void UpdateGpuChoices(GpuAdapter[] adapters, string activeGpu)
        {
            if (listedGpus == null || listedGpuSelection != settings.Gpu || !listedGpus.SequenceEqual(adapters))
            {
                listedGpus = adapters;
                listedGpuSelection = settings.Gpu;
                var options = new List<DeviceChoice> { new("", "自动选择") };
                foreach (var group in adapters.OrderBy(adapter => adapter.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(adapter => adapter.Identifier, StringComparer.Ordinal).GroupBy(adapter => adapter.Name, StringComparer.OrdinalIgnoreCase))
                {
                    int index = 0;
                    bool duplicate = group.Count() > 1;
                    foreach (var adapter in group)
                        options.Add(new DeviceChoice(adapter.Key, duplicate ? adapter.Name + "（" + ++index + "）" : adapter.Name));
                }
                var matched = GpuAdapter.Resolve(adapters, settings.Gpu);
                string selection = matched?.Key ?? settings.Gpu;
                if (!string.IsNullOrEmpty(selection) && matched == null)
                    options.Add(new DeviceChoice(selection, "不可用 · " + GpuAdapter.DisplayName(selection)));
                SetDeviceChoices(gpuChoice, options, selection);
            }
            string current = string.IsNullOrEmpty(settings.Gpu) && activeGpu != null ? "当前 " + GpuAdapter.DisplayName(activeGpu) : "";
            if (currentGpuName.Text != current) currentGpuName.Text = current;
        }

        private Control MonitorSelectorRow()
        {
            monitorChoice.DropDown += (_, __) => RefreshMonitorChoices();
            monitorChoice.SelectedIndexChanged += (_, __) =>
            {
                if (updating || monitorChoice.SelectedItem is not DeviceChoice choice || settings.Panel.Monitor == choice.Key) return;
                Change(panel => panel.Monitor = choice.Key);
            };
            return Row("帧率目标屏", monitorChoice);
        }

        public void RefreshMonitorChoices()
        {
            string selected = settings.Panel.Monitor;
            var options = new List<DeviceChoice> { new("", "自动（跟随浮窗）") };
            var screens = Screen.AllScreens;
            foreach (var screen in screens)
            {
                var size = screen.Bounds.Size;
                string device = MonitorName(screen.DeviceName);
                options.Add(new DeviceChoice(screen.DeviceName,
                    device + (screen.Primary ? " · 主显示器" : "") + $" · {size.Width}×{size.Height}"));
            }
            if (!string.IsNullOrEmpty(selected) && !screens.Any(screen => screen.DeviceName == selected))
                options.Add(new DeviceChoice(selected, "未连接 · " + MonitorName(selected)));
            SetDeviceChoices(monitorChoice, options, selected);
        }

        private static string MonitorName(string device)
        {
            string name = device[(device.LastIndexOf('\\') + 1)..];
            return name.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(7), out int index)
                ? "显示器 " + index : name;
        }

        private void SetDeviceChoices(ComboBox box, List<DeviceChoice> options, string selection)
        {
            int index = Math.Max(0, options.FindIndex(option => option.Key == selection));
            if (box.SelectedIndex == index && box.Items.Cast<DeviceChoice>().SequenceEqual(options)) return;
            bool previous = updating;
            updating = true;
            box.BeginUpdate();
            try
            {
                box.Items.Clear();
                foreach (var option in options) box.Items.Add(option);
                box.SelectedIndex = index;
            }
            finally
            {
                box.EndUpdate();
                updating = previous;
            }
        }
    }
}
