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
        /// <summary>Settings of SimHub channel <paramref name="index"/>: 0-2 Tone (clutch, brake, throttle), 3-5 Pulse.</summary>
        public override PedalSettings GetPedalsSettings(int index)
        {
            var p = (PActivePedalSettings)base.GetPedalsSettings(index);
            p.Index = index;
            if (index >= PActiveChannelsProvider.PedalCount && p.TonePedal == null)
                p.TonePedal = (PActivePedalSettings)GetPedalsSettings(index - PActiveChannelsProvider.PedalCount);
            return p;
        }

        /// <summary>Enabled flag of physical pedal 0 clutch, 1 brake, 2 throttle (held on its Tone channel).</summary>
        public bool IsPedalEnabled(int pedal) => ((PActivePedalSettings)GetPedalsSettings(pedal % PActiveChannelsProvider.PedalCount)).Enabled;
    }

    /// <summary>
    /// SimHub's per-channel settings plus an "Enabled" flag per physical pedal. Its checkbox goes in the slot SimHub's pedal
    /// page shows after "Trigger pressure level (%)" (PedalSettings.HardwareSettingsControl, empty for every stock device).
    /// The flag lives on the pedal's Tone channel (0-2); a Pulse channel (3-5) follows it and shows a note instead.
    /// </summary>
    public class PActivePedalSettings : PedalSettings
    {
        static readonly FieldInfo PropertyChangedField =
            typeof(PedalSettings).GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic);

        Control control;
        bool? enabled;

        /// <summary>SimHub channel: 0-2 Tone (clutch, brake, throttle), 3-5 Pulse. Set by PActiveHapticSettings.</summary>
        [JsonIgnore]
        public int Index { get; set; } = -1;

        /// <summary>For a Pulse channel: the same pedal's Tone channel, which holds its Enabled flag.</summary>
        [JsonIgnore]
        public PActivePedalSettings TonePedal { get; set; }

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
            get => TonePedal != null ? TonePedal.Enabled : (enabled ?? Index == 1);
            set
            {
                if (TonePedal != null)
                {
                    TonePedal.Enabled = value;
                    return;
                }
                if (enabled == value)
                    return;
                enabled = value;
                RaisePropertyChanged(nameof(Enabled));
                RaisePropertyChanged(nameof(EnabledSetting));   // SimHub saves device settings on property changes
            }
        }

        [JsonIgnore]
        public override Control HardwareSettingsControl
        {
            get
            {
                if (control != null)
                    return control;
                if (TonePedal != null)
                {
                    string pedal = PActiveChannelsProvider.PedalNames[Index - PActiveChannelsProvider.PedalCount];
                    control = new Label
                    {
                        Content = $"Pulse channel of the {pedal.ToLower()} pedal: on when \"{pedal} (Tone)\" has Enabled ticked.\n" +
                                  "Pulse only plays while the pedal is pressed (Test too: press the pedal, then click Test).\n" +
                                  "It plays exact Hz and is felt far more strongly than Tone (20 % Pulse is about 8x Tone at 100 %),\n" +
                                  "but it makes the brake value the game reads ripple (about 1 % at 20 % gain, 7 % at 100 %).\n" +
                                  "Route only braking cues there (e.g. ABS), at low gain.",
                        Margin = new Thickness(0, 8, 0, 8),
                    };
                    return control;
                }
                var box = new CheckBox
                {
                    Content = "Enabled: this pedal is a P-Active pedal (untick pedals that are not, e.g. HPR / P2000)",
                    Margin = new Thickness(0, 8, 0, 8),
                    ToolTip = "Unticked pedals get nothing from this device: no effects sent or ability to test. Your P-Active only has the pedals ticked here.",
                };
                box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Enabled)) { Source = this, Mode = BindingMode.TwoWay });
                control = box;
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
