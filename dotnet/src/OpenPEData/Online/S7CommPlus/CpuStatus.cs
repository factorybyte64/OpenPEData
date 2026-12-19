namespace OpenPEData.Online.S7CommPlus;

/// <summary>CPU status read from CPUexecUnit (RID 52). Cycle times in nanoseconds.</summary>
internal sealed record CpuStatus(int OperatingStateRaw, string OperatingState,
    long? MaxCycleTimeConfiguredNs, long? MinCycleTimeConfiguredNs,
    long? LongestCycleNs, long? ShortestCycleNs, long? LastCycleNs,
    string? OrderNumber, string? SerialNumber, string? Firmware, int? HardwareVersion, byte[]? IdentRaw);
