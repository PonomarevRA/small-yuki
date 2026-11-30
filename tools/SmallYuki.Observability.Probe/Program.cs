using SmallYuki.Observability;

if (args.Length != 2 || !Path.IsPathFullyQualified(args[0]) || !int.TryParse(args[1], out var count) || count is < 1 or > 20)
    throw new ArgumentException("Usage: <explicit temporary journal directory> <1..20 synthetic operations>");
var options = new ObservabilityOptions(args[0]);
var path = options.Directory;
var temporaryRoot = new ObservabilityOptions(Path.GetTempPath()).Directory + Path.DirectorySeparatorChar;
var pathComparison = OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
if (!path.StartsWith(temporaryRoot, pathComparison) &&
    !(OperatingSystem.IsMacOS() && path.StartsWith("/private/tmp/", pathComparison)))
    throw new ArgumentException("Synthetic producer requires a temporary directory.");
await using var journal = new OperationJournal(options, "mcp");
if (!journal.Enabled) throw new InvalidOperationException("Synthetic journal unavailable.");
for (var index = 0; index < count; index++)
{
    using var operation = journal.Begin("ModelRequest");
    operation.Complete(index % 2 == 0 ? "succeeded" : "failed");
}
