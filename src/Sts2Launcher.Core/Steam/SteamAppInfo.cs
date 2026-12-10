using SteamKit2;

namespace Sts2Launcher.Core.Steam;

/// <summary>A Steam branch (public, beta, …) of the game.</summary>
public sealed record SteamBranch(string Name, uint BuildId, DateTimeOffset? UpdatedAt, bool PasswordRequired, string? Description, ulong? ManifestId)
{
    public string Label
    {
        get
        {
            string name = Name == "public" ? "正式版 (public)" : Name;
            string when = UpdatedAt is { } t ? $"，{t.ToLocalTime():yyyy-MM-dd}" : "";
            string lockText = PasswordRequired ? "，需要密码" : "";
            return $"{name}（build {BuildId}{when}{lockText}）";
        }
    }
}

/// <summary>The parts of the game's PICS app info the downloader needs.</summary>
public sealed record SteamAppInfo(uint AppId, string? Name, uint DepotId, IReadOnlyList<SteamBranch> Branches, uint WorkshopDepotId = 0)
{
    public SteamBranch? FindBranch(string name) =>
        Branches.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads app info as returned by PICSGetProductInfo. Picks the depot for the current platform.</summary>
    public static SteamAppInfo Parse(uint appId, KeyValue appInfo, uint preferredDepotId)
    {
        string? name = Value(appInfo["common"]["name"]);
        var depots = appInfo["depots"];
        uint depotId = ChooseDepot(depots, preferredDepotId);
        var depot = depotId == 0 ? KeyValue.Invalid : depots[depotId.ToString()];

        var branches = new List<SteamBranch>();
        foreach (var branch in depots["branches"].Children)
        {
            if (branch.Name is not { Length: > 0 } branchName) continue;
            uint.TryParse(Value(branch["buildid"]), out uint buildId);
            DateTimeOffset? updated = long.TryParse(Value(branch["timeupdated"]), out long unix)
                ? DateTimeOffset.FromUnixTimeSeconds(unix)
                : null;
            bool password = Value(branch["pwdrequired"]) is "1" or "true";
            branches.Add(new SteamBranch(branchName, buildId, updated, password, Value(branch["description"]), ManifestOf(depot, branchName)));
        }
        branches.Sort((a, b) =>
        {
            if (a.Name == "public") return -1;
            if (b.Name == "public") return 1;
            return Nullable.Compare(b.UpdatedAt, a.UpdatedAt);
        });
        uint.TryParse(Value(depots["workshopdepot"]), out uint workshopDepot);
        return new SteamAppInfo(appId, name, depotId, branches, workshopDepot == 0 ? appId : workshopDepot);
    }

    private static uint ChooseDepot(KeyValue depots, uint preferred)
    {
        if (depots[preferred.ToString()] != KeyValue.Invalid) return preferred;
        foreach (var child in depots.Children)
        {
            if (!uint.TryParse(child.Name, out uint id)) continue;
            string? os = Value(child["config"]["oslist"]);
            if (os != null && os.Contains(GamePlatform.Current.SteamOsName, StringComparison.OrdinalIgnoreCase) && child["manifests"] != KeyValue.Invalid)
            {
                return id;
            }
        }
        return 0;
    }

    /// <summary>Handles both "manifests/public/gid" (current) and "manifests/public" = gid (older) layouts.</summary>
    private static ulong? ManifestOf(KeyValue depot, string branch)
    {
        if (depot == KeyValue.Invalid) return null;
        var node = depot["manifests"][branch];
        if (node == KeyValue.Invalid) return null;
        string? gid = node.Children.Count > 0 ? Value(node["gid"]) : node.Value;
        return ulong.TryParse(gid, out ulong id) ? id : null;
    }

    private static string? Value(KeyValue kv) => kv == KeyValue.Invalid ? null : kv.Value;
}
