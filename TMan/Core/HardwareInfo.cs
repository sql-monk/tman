using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static TMan.Native.NativeMethods;

namespace TMan.Core;

public sealed class CpuStatic
{
    public string Name = "Процесор";
    public double BaseMhz;
    public int Sockets, Cores, Logical, PCores, ECores, NumaNodes;
    public long L1, L2, L3;
    public bool Smt;
    public string Virtualization = "—";
    public byte[] EfficiencyClass = []; // per logical processor
    public bool Hybrid => PCores > 0 && ECores > 0;
}

public sealed class MemModule
{
    public string Locator = "", Manufacturer = "", PartNumber = "", Type = "", FormFactor = "";
    public ulong Capacity;
    public uint Speed, ConfiguredSpeed;
}

public sealed class MemStatic
{
    public ulong Installed;
    public int Slots;
    public List<MemModule> Modules = [];
}

public sealed class DiskStatic
{
    public int Number;
    public string Model = "", Media = "", Bus = "";
    public ulong Size;
}

public sealed class GpuStatic
{
    public string Name = "", DriverVersion = "", DriverDate = "", Processor = "";
}

/// <summary>Static hardware description (WMI + CPUID topology). Loaded once in the background.</summary>
public static class HardwareInfo
{
    public static CpuStatic Cpu { get; private set; } = new();
    public static MemStatic Memory { get; private set; } = new();
    public static List<DiskStatic> Disks { get; private set; } = [];
    public static List<GpuStatic> Gpus { get; private set; } = [];
    public static bool Loaded { get; private set; }

    public static void Load()
    {
        Cpu = LoadCpu();
        Memory = LoadMemory();
        Disks = LoadDisks();
        Gpus = LoadGpus();
        Loaded = true;
    }

    private static IEnumerable<ManagementBaseObject> Wmi(string query, string scope = @"root\cimv2")
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch { /* WMI unavailable */ }
        return list;
    }

    private static T? Prop<T>(ManagementBaseObject o, string name)
    {
        try
        {
            var v = o[name];
            if (v == null) return default;
            return (T)Convert.ChangeType(v, typeof(T));
        }
        catch { return default; }
    }

    private static CpuStatic LoadCpu()
    {
        var c = new CpuStatic { Logical = Environment.ProcessorCount };
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            c.Name = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? c.Name;
            if (key?.GetValue("~MHz") is int mhz) c.BaseMhz = mhz;
        }
        catch { }

        // Topology: cores, efficiency classes (P/E cores), caches.
        int len = 0;
        GetLogicalProcessorInformationEx(0xFFFF, IntPtr.Zero, ref len);
        if (len > 0)
        {
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (GetLogicalProcessorInformationEx(0xFFFF, buf, ref len))
                {
                    var eff = new byte[Math.Max(c.Logical, 64)];
                    var coreClasses = new List<byte>();
                    int off = 0;
                    while (off < len)
                    {
                        IntPtr p = buf + off;
                        int rel = Marshal.ReadInt32(p, 0);
                        int size = Marshal.ReadInt32(p, 4);
                        switch (rel)
                        {
                            case 0: // RelationProcessorCore
                                byte flags = Marshal.ReadByte(p, 8);
                                byte ec = Marshal.ReadByte(p, 9);
                                if (flags == 1) c.Smt = true;
                                coreClasses.Add(ec);
                                long mask = Marshal.ReadInt64(p, 32);
                                int group = Marshal.ReadInt16(p, 40);
                                for (int b = 0; b < 64; b++)
                                    if ((mask & (1L << b)) != 0)
                                    {
                                        int idx = group * 64 + b;
                                        if (idx < eff.Length) eff[idx] = ec;
                                    }
                                break;
                            case 1: c.NumaNodes++; break;
                            case 2: // RelationCache
                                byte level = Marshal.ReadByte(p, 8);
                                long csize = (uint)Marshal.ReadInt32(p, 12);
                                if (level == 1) c.L1 += csize;
                                else if (level == 2) c.L2 += csize;
                                else if (level == 3) c.L3 += csize;
                                break;
                            case 3: c.Sockets++; break;
                        }
                        if (size <= 0) break;
                        off += size;
                    }
                    c.Cores = coreClasses.Count;
                    if (coreClasses.Count > 0 && coreClasses.Distinct().Count() > 1)
                    {
                        byte maxClass = coreClasses.Max();
                        c.PCores = coreClasses.Count(x => x == maxClass);
                        c.ECores = coreClasses.Count - c.PCores;
                    }
                    c.EfficiencyClass = eff;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        bool fw = false;
        foreach (var o in Wmi("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor"))
            fw |= Prop<bool>(o, "VirtualizationFirmwareEnabled");
        bool hv = Wmi("SELECT HypervisorPresent FROM Win32_ComputerSystem").Any(o => Prop<bool>(o, "HypervisorPresent"));
        c.Virtualization = hv ? "Увімкнено (гіпервізор активний)" : fw ? "Увімкнено" : "Вимкнено";
        return c;
    }

    private static MemStatic LoadMemory()
    {
        var m = new MemStatic();
        if (GetPhysicallyInstalledSystemMemory(out ulong kb)) m.Installed = kb * 1024;
        foreach (var o in Wmi("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
            m.Slots += Prop<int>(o, "MemoryDevices");
        foreach (var o in Wmi("SELECT Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, DeviceLocator, FormFactor, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
        {
            m.Modules.Add(new MemModule
            {
                Capacity = Prop<ulong>(o, "Capacity"),
                Speed = Prop<uint>(o, "Speed"),
                ConfiguredSpeed = Prop<uint>(o, "ConfiguredClockSpeed"),
                Manufacturer = (Prop<string>(o, "Manufacturer") ?? "").Trim(),
                PartNumber = (Prop<string>(o, "PartNumber") ?? "").Trim(),
                Locator = (Prop<string>(o, "DeviceLocator") ?? "").Trim(),
                FormFactor = Prop<ushort>(o, "FormFactor") switch { 8 => "DIMM", 12 => "SODIMM", 13 => "SRIMM", 0 => "", var x => $"#{x}" },
                Type = Prop<uint>(o, "SMBIOSMemoryType") switch
                {
                    20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3",
                    30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", 0 => "", var x => $"#{x}"
                }
            });
        }
        return m;
    }

    private static List<DiskStatic> LoadDisks()
    {
        var list = new List<DiskStatic>();
        foreach (var o in Wmi("SELECT DeviceId, FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            if (!int.TryParse(Prop<string>(o, "DeviceId"), out int num)) continue;
            list.Add(new DiskStatic
            {
                Number = num,
                Model = (Prop<string>(o, "FriendlyName") ?? "").Trim(),
                Size = Prop<ulong>(o, "Size"),
                Media = Prop<ushort>(o, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" },
                Bus = Prop<ushort>(o, "BusType") switch
                {
                    1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "1394", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID",
                    9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 15 => "Віртуальний", 16 => "Storage Spaces",
                    17 => "NVMe", 18 => "SCM", 19 => "UFS", _ => ""
                }
            });
        }
        if (list.Count == 0)
        {
            foreach (var o in Wmi("SELECT Index, Model, Size, InterfaceType FROM Win32_DiskDrive"))
                list.Add(new DiskStatic
                {
                    Number = Prop<int>(o, "Index"),
                    Model = (Prop<string>(o, "Model") ?? "").Trim(),
                    Size = Prop<ulong>(o, "Size"),
                    Bus = Prop<string>(o, "InterfaceType") ?? ""
                });
        }
        return list;
    }

    private static List<GpuStatic> LoadGpus()
    {
        var list = new List<GpuStatic>();
        foreach (var o in Wmi("SELECT Name, DriverVersion, DriverDate, VideoProcessor FROM Win32_VideoController"))
        {
            string date = Prop<string>(o, "DriverDate") ?? "";
            if (date.Length >= 8) date = $"{date[6..8]}.{date[4..6]}.{date[..4]}";
            list.Add(new GpuStatic
            {
                Name = (Prop<string>(o, "Name") ?? "").Trim(),
                DriverVersion = Prop<string>(o, "DriverVersion") ?? "",
                DriverDate = date,
                Processor = Prop<string>(o, "VideoProcessor") ?? ""
            });
        }
        return list;
    }
}
