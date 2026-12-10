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
