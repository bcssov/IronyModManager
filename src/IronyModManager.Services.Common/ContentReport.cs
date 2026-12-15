using System;
using System.Collections.Generic;

namespace IronyModManager.Services.Common;

public sealed record ReportFile(string File, string Hash);
public sealed record ReportGroup(string Name, IReadOnlyList<ReportFile> Reports, int ReportType);
public sealed record ReportStats(int Groups, int Files, long Bytes, int Excluded, int Unavailable, int Failed,
    int Ambiguous, int Changed, int Missing, int Extra, int MissingGroups, int ExtraGroups);
public sealed record ReportResult(string Status, byte[] Content, ReportStats Stats, string[] ProtectedRoots);
