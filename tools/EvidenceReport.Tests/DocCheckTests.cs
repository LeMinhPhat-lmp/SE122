using EvidenceReport;
using Xunit;

namespace EvidenceReport.Tests;

public sealed class DocCheckTests
{
  [Fact]
  public void MissingIds_ExcludesArchivedHistory()
  {
    var docs = Path.Combine(Path.GetTempPath(), "doc-checks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(docs, "archive"));
    try
    {
      File.WriteAllText(Path.Combine(docs, "current.md"), "Current documentation.");
      File.WriteAllText(Path.Combine(docs, "archive", "old.md"), "Historical IT_W99_99.");

      Assert.Empty(DocChecks.MissingIds(docs, new Dictionary<string, TestRef>()));
    }
    finally
    {
      Directory.Delete(docs, recursive: true);
    }
  }
}
