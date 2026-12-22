namespace TMan.Core;

/// <summary>
/// The slow first reads (processes with their version info, PDH counters, service configuration), started in parallel
/// before the window exists, so that the process list is ready about when the window is.
/// </summary>
public sealed class WarmStart
{
    public Task<(ProcessCollector Collector, ProcessSnapshot First)> Processes { get; } = Task.Run(() =>
    {
        var c = new ProcessCollector();
        var first = c.Collect(null);
        StartupTrace.Mark("bg:processes");
        return (c, first);
    });

    public Task<SystemCollector> System { get; } = Task.Run(() =>
    {
        var c = new SystemCollector();
        StartupTrace.Mark("bg:system");
        return c;
    });

    public Task<(List<ServiceStatusRaw> Status, Dictionary<string, ServiceConfigRaw> Configs)> Services { get; } = Task.Run(() =>
    {
        var status = ServiceManager.EnumStatus();
        var configs = ServiceManager.QueryConfigs(status.Select(s => s.Name).ToList());
        StartupTrace.Mark("bg:services");
        return (status, configs);
    });
}
