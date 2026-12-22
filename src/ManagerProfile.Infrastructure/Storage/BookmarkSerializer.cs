using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Storage;

public static class BookmarkSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string SerializeChromiumJson(BookmarkDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var nextId = 1;

        var payload = new ChromiumBookmarksFile
        {
            Checksum = string.Empty,
            Version = 1,
            Roots = new ChromiumBookmarkRoots
            {
                BookmarkBar = BuildRoot("bookmark_bar", "Bookmarks bar", document.BookmarkBar, ref nextId),
                Other = BuildRoot("other", "Other bookmarks", document.Other, ref nextId),
                Synced = BuildRoot("synced", "Mobile bookmarks", document.Synced, ref nextId),
            },
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static BookmarkDocument DeserializeChromiumJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("Chromium Bookmarks JSON content is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("roots", out var roots) ||
            roots.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Invalid Chromium Bookmarks JSON: missing 'roots' object.");
        }

        return new BookmarkDocument
        {
            BookmarkBar = ParseRootChildren(roots, "bookmark_bar"),
            Other = ParseRootChildren(roots, "other"),
            Synced = ParseRootChildren(roots, "synced"),
        };
    }

    public static int CountUrls(BookmarkDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return CountNodes(document.BookmarkBar) + CountNodes(document.Other) + CountNodes(document.Synced);
    }

    private static int CountNodes(IEnumerable<BookmarkNode> nodes)
    {
        var count = 0;
        foreach (var node in nodes)
        {
            if (string.Equals(node.Type, "folder", StringComparison.OrdinalIgnoreCase))
            {
                count += CountNodes(node.Children);
            }
            else if (!string.IsNullOrWhiteSpace(node.Url))
            {
                count++;
            }
        }

        return count;
    }

    private static ChromiumBookmarkNode BuildRoot(string fallbackId, string name, List<BookmarkNode> children, ref int nextId)
    {
        return new ChromiumBookmarkNode
        {
            Id = fallbackId,
            Name = name,
            Type = "folder",
            Children = ToChromiumNodes(children, ref nextId),
        };
    }

    private static List<ChromiumBookmarkNode> ToChromiumNodes(List<BookmarkNode> nodes, ref int nextId)
    {
        var list = new List<ChromiumBookmarkNode>(nodes.Count);
        foreach (var node in nodes)
        {
            list.Add(ToChromiumNode(node, ref nextId));
        }

        return list;
    }

    private static ChromiumBookmarkNode ToChromiumNode(BookmarkNode node, ref int nextId)
    {
        var id = string.IsNullOrWhiteSpace(node.Id) ? (nextId++).ToString() : node.Id;
        if (string.Equals(node.Type, "folder", StringComparison.OrdinalIgnoreCase))
        {
            return new ChromiumBookmarkNode
            {
                Id = id,
                Name = node.Name,
                Type = "folder",
                Children = ToChromiumNodes(node.Children, ref nextId),
            };
        }

        return new ChromiumBookmarkNode
        {
            Id = id,
            Name = node.Name,
            Type = "url",
            Url = node.Url ?? string.Empty,
        };
    }

    private static List<BookmarkNode> ParseRootChildren(JsonElement roots, string rootKey)
    {
        if (!roots.TryGetProperty(rootKey, out var rootNode) || rootNode.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        if (!rootNode.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<BookmarkNode>();
        foreach (var child in children.EnumerateArray())
        {
            result.Add(ParseNode(child));
        }

        return result;
    }

    private static BookmarkNode ParseNode(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Bookmark node must be a JSON object.");
        }

        var type = element.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
            ? typeProp.GetString() ?? "url"
            : "url";
        var id = element.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
            ? idProp.GetString() ?? string.Empty
            : string.Empty;
        var name = element.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString() ?? string.Empty
            : string.Empty;

        var node = new BookmarkNode
        {
            Id = id,
            Name = name,
            Type = type,
        };

        if (string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase))
        {
            if (element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    node.Children.Add(ParseNode(child));
                }
            }
        }
        else if (element.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
        {
            node.Url = urlProp.GetString();
        }

        return node;
    }

    private sealed class ChromiumBookmarksFile
    {
        [JsonPropertyName("checksum")]
        public string Checksum { get; set; } = string.Empty;

        [JsonPropertyName("roots")]
        public ChromiumBookmarkRoots Roots { get; set; } = new();

        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;
    }

    private sealed class ChromiumBookmarkRoots
    {
        [JsonPropertyName("bookmark_bar")]
        public ChromiumBookmarkNode BookmarkBar { get; set; } = new();

        [JsonPropertyName("other")]
        public ChromiumBookmarkNode Other { get; set; } = new();

        [JsonPropertyName("synced")]
        public ChromiumBookmarkNode Synced { get; set; } = new();
    }

    private sealed class ChromiumBookmarkNode
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = "url";

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("children")]
        public List<ChromiumBookmarkNode>? Children { get; set; }
    }
}
