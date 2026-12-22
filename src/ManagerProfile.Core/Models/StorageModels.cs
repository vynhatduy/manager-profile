namespace ManagerProfile.Core.Models;

public sealed class BrowserCookie
{
    public string Domain { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Path { get; set; } = "/";
    public double? ExpiresUnixSeconds { get; set; }
    public bool HttpOnly { get; set; }
    public bool Secure { get; set; }
    public string SameSite { get; set; } = "Lax";
    public bool HostOnly { get; set; }
}

public sealed class BookmarkNode
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "url";
    public string? Url { get; set; }
    public List<BookmarkNode> Children { get; set; } = [];
}

public sealed class BookmarkDocument
{
    public List<BookmarkNode> BookmarkBar { get; set; } = [];
    public List<BookmarkNode> Other { get; set; } = [];
    public List<BookmarkNode> Synced { get; set; } = [];
}
