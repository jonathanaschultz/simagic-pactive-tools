using System;
using System.Collections.Generic;
using System.Linq;
using BA63Driver; // the existing Simagic HPR driver bundled with Simhub - the core of our implementation comes from here
using SimHub.Plugins.DataPlugins.ShakeItV3.Device;
using SimHub.Plugins.DataPlugins.ShakeItV3.Device.HapticDevices;
using GameReaderCommon.Enums;
using SimHub.Plugins.DataPlugins.ShakeItV3.Device.MotorsWithFrequency;
using SimHub.Plugins.DataPlugins.ShakeItV3.EffectsContainers;
using SimHub.Plugins.Devices;
using SimHub.Plugins.Devices.Regisry;
using SimHub.Plugins.OutputPlugins.GraphicalDash.PSE;

namespace PActiveSimHub
{
    /// <summary>SimHub's device manager wrapper: Display() hands each new state to the driver's sender thread.</summary>
    public class PActiveManager : USBGenericManagerSerial<PActiveDriver, MotorStates>
    {
        readonly PActiveChannelsProvider provider;

        public PActiveManager(PActiveChannelsProvider provider)
        {
            this.provider = provider;
        }

        public override PActiveDriver GetDriver() => PActiveDriver.Open();

        protected override bool DisplayCore(PActiveDriver device, MotorStates data, bool force)
        {
            var settings = provider.PedalsSettings;   // same call SimHub makes on every UpdateOutput
            device.SetEnabledPedals(settings.IsPedalEnabled(0), settings.IsPedalEnabled(1), settings.IsPedalEnabled(2));
            device.SetStates(data);
            return true;
        }

        public override IEnumerable<string> GetSerialNumbers() => Enumerable.Empty<string>();
    }

    /// <summary>
    /// Same channel provider SimHub uses for the HPR pedals (and, via the same override, the TB-RS), with a P-Active
    /// driver, the wider P-Active frequency range, and SIX channels instead of three: each pedal twice, once per
    /// vibration channel of the pedal, so every SimHub effect can be routed to Tone or Pulse on its own:
    ///   0 Clutch (Tone), 1 Brake (Tone), 2 Throttle (Tone)    -> RunEffects (smooth; barely touches the brake input)
    ///   3 Clutch (Pulse), 4 Brake (Pulse), 5 Throttle (Pulse) -> report 0x03 (stronger; shakes the brake input ~10 %)
    /// Tone keeps SimHub's usual indices 0-2, so existing profiles keep their routing. The pedal plays both at once.
    /// Re-declares IShakeItChannelsInfoProvider to replace the base class's (non-virtual) default routing.
    /// </summary>
    public class PActiveChannelsProvider : MotorsWithFrequencyChannelsSettingsProvider<PActiveHapticSettings>, IShakeItChannelsInfoProvider
    {
        public const int PedalCount = 3;
        public static readonly string[] PedalNames = { "Clutch", "Brake", "Throttle" };

        protected override List<ChannelInformation> GetChannelsList()
        {
            var list = new List<ChannelInformation>();
            foreach (var kind in new[] { "Tone", "Pulse" })
                foreach (var pedal in PedalNames)
                    list.Add(new ChannelInformation { Name = $"{pedal} ({kind})" });
            return list;
        }

        // Default routes created since this thread's last GetChannels call (SimHub's output and UI threads both get here).
        [ThreadStatic] static List<ChannelActivation> newRoutes;

        /// <summary>
        /// SimHub calls this at the start of every pass over an effect's channels, then asks CreateDefaultActivationFor for
        /// each channel that has no saved route, in channel order.
        /// </summary>
        public new List<ChannelInformation> GetChannels(MotorsWithFrequencyOutputManagerBase manager)
        {
            newRoutes?.Clear();
            return base.GetChannels(manager);
        }

        /// <summary>
        /// Default route for a channel an effect has no saved entry for: Tone on (SimHub's own default), Pulse off.
        /// SimHub does not say which channel it is asking about, so count: routes saved by the three-channel versions lack
        /// only Pulse channels (at most 3 requests in a pass: all off), while a new or never-played effect lacks all six,
        /// and then the first three are Tone. Those turn on at the sixth request, within the same pass.
        /// </summary>
        public new ChannelActivation CreateDefaultActivationFor(FFBPlacement placement, MotorsWithFrequencyOutputManagerBase manager)
        {
            var created = newRoutes ?? (newRoutes = new List<ChannelActivation>());
            var route = new ChannelActivation { IsEnabled = false };
            created.Add(route);
            if (created.Count == 2 * PedalCount)
            {
                for (int i = 0; i < PedalCount; i++)
                    created[i].IsEnabled = true;
                created.Clear();
            }
            return route;
        }

        /// <summary>"Inverted" swaps channels as 2 - i, which only works for three channels.</summary>
        public override bool CanReverse => false;

        public override bool DisplaySerial => false;

        public override string InformationBanner =>
            "Community plugin, not made or supported by Simagic. Turn the P-Active effects off in SimPro Manager so the two do not fight, and keep SimPro Manager running: it owns the pedal session and its force/travel settings.";

        protected override IUSBGenericManagerSerial<MotorStates> CreateManager() => new PActiveManager(this);

        public override FrequencyRange HardwareFrequencyRange() => new FrequencyRange(5, 200); // totally guessing here. don't have hard info on the supported frequencies on the active pedals, but safety limits should probably be put in-place
    }

    /// <summary>Found by SimHub's DevicesPlugin, which scans every DLL in its folder for IDeviceDescriptorsRegistry.</summary>
    public class PActiveDevicesRegistry : IDeviceDescriptorsRegistry
    {
        public IEnumerable<DeviceDescriptor> GetDevices()
        {
            yield return new DeviceDescriptor
            {
                DeviceTypeID = "6B0E2C4D-8F51-4A39-9C1B-5D7A0E3F2A61",
                MaximumInstances = 1,
                Name = "Simagic P-Active Pedals (community)",
                Factory = CreateInstance,
                Brand = Brands.BrandSimagic,
                DetectionDescriptor = new USBRequest(PActiveDriver.Vid, PActiveDriver.Pid), // todo: determine if different production runs use different PIDs. will likely change with later hardware revisions
            };
        }

        // ShakeItV3DeviceInstance<,> and MotorsWithFrequencyOutputManager are internal to SimHub.Plugins,
        // so build the same generic type SimHub uses for the HPR, by reflection.
        static DeviceInstance CreateInstance()
        {
            var asm = typeof(MotorsWithFrequencyOutputManagerBase).Assembly;
            Type outputManager = asm.GetType("SimHub.Plugins.DataPlugins.ShakeItV3.Device.MotorsWithFrequency.MotorsWithFrequencyOutputManager", true);
            Type settings = typeof(ShakeitSettingsMotorsWithFrequencyOutputManagerBase<,>).MakeGenericType(outputManager, typeof(PActiveChannelsProvider));
            Type instance = asm.GetType("SimHub.Plugins.DataPlugins.ShakeItV3.Device.ShakeItV3DeviceInstance`2", true).MakeGenericType(outputManager, settings);
            return (DeviceInstance)Activator.CreateInstance(instance, nonPublic: true);
        }
    }
}
