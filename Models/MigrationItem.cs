using DevClean.Mvvm;
using DevClean.Utilities;

namespace DevClean.Models;

public sealed record MigrationDefinition(string Id, string Name, string Source, string Description, string[] Processes);

public sealed class MigrationItem : ObservableObject
{
    public required MigrationDefinition Definition { get; init; }
    public string Name => Definition.Name;
    public string Source => Definition.Source;
    public string Description => Definition.Description;
    public required string Target { get; init; }
    public long SizeBytes { get; set; }
    public string SizeText => ByteFormat.Size(SizeBytes);
    public string Status { get; set; } = string.Empty;
    public bool CanMigrate { get; set; }
    public bool CanRestore { get; set; }
    public bool CanRelease { get; set; }
}
