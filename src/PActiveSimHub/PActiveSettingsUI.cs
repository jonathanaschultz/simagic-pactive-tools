using System;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Newtonsoft.Json;
using SimHub.Plugins.DataPlugins.ShakeItV3.Device.HapticDevices;

namespace PActiveSimHub
{
    /// <summary>
    /// The P-Active device's own settings object. SimHub keeps one per device and finds it on load by its
    /// class name ("TypeName": "PActiveHapticSettings"), scanning every DLL in its folder (static check:
    /// AbstractConverter + PluginFinder; indirect subclasses such as SimagicHapticSettings are found the same way).
    /// Must not derive from SimagicHapticSettings: SimHub's store looks settings up with OfType&lt;T&gt;().
    /// </summary>
    public class PActiveHapticSettings : DefaultHapticsSettings<PActivePedalSettings>
    {
        public override PedalSettings GetPedalsSettings(int index)
        {
            var p = (PActivePedalSettings)base.GetPedalsSettings(index);
            p.Index = index;
            return p;
        }

        /// <summary>Enabled flag of pedal index 0 clutch, 1 brake, 2 throttle.</summary>
        public bool IsPedalEnabled(int index) => ((PActivePedalSettings)GetPedalsSettings(index)).Enabled;

        /// <summary>True when pedal index uses the Pulse output (report 0x03), false for Tone (RunEffects).</summary>
        public bool IsPulseOutput(int index) => ((PActivePedalSettings)GetPedalsSettings(index)).PulseOutput;
    }

    /// <summary>
    /// SimHub's per-pedal settings plus an "Enabled" flag. Its checkbox goes in the slot SimHub's pedal page shows after
    /// "Trigger pressure level (%)" (PedalSettings.HardwareSettingsControl, empty for every stock device).
    /// </summary>
    public class PActivePedalSettings : PedalSettings
    {
        static readonly FieldInfo PropertyChangedField =
            typeof(PedalSettings).GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic);

        Control control;
        bool? enabled;
        string output;

        /// <summary>Pedal slot: 0 clutch, 1 brake, 2 throttle. Set by PActiveHapticSettings.</summary>
        [JsonIgnore]
        public int Index { get; set; } = -1;

        /// <summary>Saved value; null until the user changes it, so the default can depend on the slot.</summary>
        [JsonProperty("PActiveEnabled")]
        public bool? EnabledSetting
        {
            get => enabled;
            set => enabled = value;
        }

        /// <summary>Default: brake only (the common P-Active setup: active brake only, non-active clutch and throttle).</summary>
        [JsonIgnore]
        public bool Enabled
        {
            get => enabled ?? Index == 1;
            set
            {
                if (enabled == value)
                    return;
                enabled = value;
                RaisePropertyChanged(nameof(Enabled));
                RaisePropertyChanged(nameof(EnabledSetting));   // SimHub saves device settings on property changes
            }
        }

        /// <summary>Saved output channel: "Tone" (RunEffects) or "Pulse" (report 0x03); null = default (Tone).</summary>
        [JsonProperty("PActiveOutput")]
        public string OutputSetting
        {
            get => output;
            set => output = value;
        }

        /// <summary>
        /// Tone (default): RunEffects, the smooth tone SimPro uses for most effects; barely touches the brake signal.
        /// Pulse: report 0x03, exact Hz, rectangular pulses, felt more strongly, but the pulses push on the load cell, so the
        /// brake value the game reads jumps ~10 % per tick while one plays (measured in iRacing; SimPro's own ABS effect,
        /// which uses the same channel, does the same).
        /// </summary>
        [JsonIgnore]
        public bool PulseOutput
        {
            get => output == "Pulse";
            set
            {
                if (PulseOutput == value && output != null)
                    return;
                output = value ? "Pulse" : "Tone";
                RaisePropertyChanged(nameof(PulseOutput));
                RaisePropertyChanged(nameof(OutputIndex));
                RaisePropertyChanged(nameof(OutputSetting));
            }
        }

        /// <summary>ComboBox index: 0 Tone, 1 Pulse.</summary>
        [JsonIgnore]
        public int OutputIndex
        {
            get => PulseOutput ? 1 : 0;
            set => PulseOutput = value == 1;
        }

        [JsonIgnore]
        public override Control HardwareSettingsControl
        {
            get
            {
                if (control != null)
                    return control;
                var box = new CheckBox
                {
                    Content = "Enabled: this pedal is a P-Active pedal (untick pedals that are not, e.g. HPR / P2000)",
                    Margin = new Thickness(0, 8, 0, 8),
                    ToolTip = "Unticked pedals get nothing from this device: no effects sent or ability to test. Your P-Active only has the pedals ticked here.",
                };
                box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Enabled)) { Source = this, Mode = BindingMode.TwoWay });

                var combo = new ComboBox
                {
                    Width = 330,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    ToolTip = "Tone: the smooth RunEffects tone; barely affects the brake value the game reads (needs SimPro Manager running). " +
                              "Pulse: exact frequency and felt more strongly, but while it plays the brake value the game reads jumps by about 10 % " +
                              "(the pulses push on the load cell; SimPro's own ABS effect does the same).",
                };
                combo.Items.Add("Tone (RunEffects, smooth; recommended)");
                combo.Items.Add("Pulse (report 0x03, stronger, disturbs brake input)");
                combo.SetBinding(Selector.SelectedIndexProperty, new Binding(nameof(OutputIndex)) { Source = this, Mode = BindingMode.TwoWay });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                row.Children.Add(new Label { Content = "Output:", Padding = new Thickness(0, 4, 8, 4) });
                row.Children.Add(combo);

                var panel = new StackPanel();
                panel.Children.Add(box);
                panel.Children.Add(row);
                control = new ContentControl { Content = panel, Focusable = false };
                return control;
            }
        }

        void RaisePropertyChanged(string name)
        {
            try
            {
                (PropertyChangedField?.GetValue(this) as PropertyChangedEventHandler)?.Invoke(this, new PropertyChangedEventArgs(name));
            }
            catch (Exception e)
            {
                PActiveDriver.Log("PropertyChanged failed: " + e.Message);
            }
        }
    }
}
