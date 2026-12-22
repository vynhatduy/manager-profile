namespace ManagerProfile.Core.Entities;

public sealed class BrowserExtension
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string Path { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsEnabledByDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
