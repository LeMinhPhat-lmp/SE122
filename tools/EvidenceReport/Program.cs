using EvidenceReport;

// Usage: EvidenceReport --run-dir <note/yyyyMMdd-HHmmss>
// Reads run-info.json, evidence/raw/* and evidence/status/* and writes 00..04 reports into the run directory.
var runDir = args.Length == 2 && args[0] == "--run-dir" ? args[1] : null;
if (runDir is null || !File.Exists(Path.Combine(runDir, "run-info.json")))
{
  Console.Error.WriteLine("Usage: EvidenceReport --run-dir <run directory containing run-info.json>");
  return 2;
}

ReportWriter.WriteAll(runDir);
Console.WriteLine($"reports written to {runDir}");
return 0;
