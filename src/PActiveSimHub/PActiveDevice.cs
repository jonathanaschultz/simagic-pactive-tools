using System;
using System.Collections.Generic;
using System.Linq;
using BA63Driver; // the existing Simagic HPR driver bundled with Simhub - the core of our implementation comes from here
using SimHub.Plugins.DataPlugins.ShakeItV3.Device;
using SimHub.Plugins.DataPlugins.ShakeItV3.Device.HapticDevices;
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
            device.SetPulseOutput(settings.IsPulseOutput(0), settings.IsPulseOutput(1), settings.IsPulseOutput(2));
            device.SetStates(data);
            return true;
        }

        public override IEnumerable<string> GetSerialNumbers() => Enumerable.Empty<string>();
    }

    /// <summary>
    /// Same channel provider SimHub uses for the HPR pedals (and, via the same override, the TB-RS),
    /// with a P-Active driver and the wider P-Active frequency range.
    /// </summary>
    public class PActiveChannelsProvider : MotorsWithFrequencyChannelsSettingsProvider<PActiveHapticSettings>
    {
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
