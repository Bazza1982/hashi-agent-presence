using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hashiko.Presence;

/// <summary>A draft belongs to the original HASHI instance and conversation generation.</summary>
public sealed record SafeVoiceDraftScope(
    HashiInstanceBindingSnapshot Binding, string SessionId, int ContextGeneration)
{
    public bool IsValid => Binding != null && Binding.IsConfigured &&
        !string.IsNullOrWhiteSpace(SessionId) && ContextGeneration > 0;
}

public sealed record SafeVoiceDraft(
    SafeVoiceDraftScope Scope, string Text, string InteractionId = "", string Snapshot = "",
    string[]? KeptPendingIds = null);

/// <summary>Private local drafts; a failed write leaves the previous copy intact.</summary>
public sealed class SafeVoiceDraftStore
{
    private readonly string _directory;
    public SafeVoiceDraftStore(string? directory = null) =>
        _directory = directory ?? Path.Combine(AppSettings.AppDataDir, "voice-drafts");

    private string PathFor(SafeVoiceDraftScope scope)
    {
        if (!scope.IsValid) throw new ArgumentException("Invalid draft scope");
        var identity = scope.Binding.InstanceId + "\n" + scope.Binding.BaseUrl + "\n" +
            scope.SessionId + "\n" + scope.ContextGeneration;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        return Path.Combine(_directory, key + ".json");
    }

    public SafeVoiceDraft? Load(SafeVoiceDraftScope scope)
    {
        var path = PathFor(scope);
        SafeVoiceDraft draft;
        try
        {
            using var stream = File.OpenRead(path);
            draft = JsonSerializer.Deserialize<SafeVoiceDraft>(stream)
                ?? throw new InvalidDataException("Invalid saved draft");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if (draft.Scope != scope || draft.Text == null || draft.InteractionId == null || draft.Snapshot == null)
            throw new InvalidDataException("Saved draft scope or content is invalid");
        return draft;
    }

    /// <summary>Read existing local drafts without contacting HASHI.</summary>
    public IReadOnlyList<SafeVoiceDraft> List(out bool unreadable)
    {
        unreadable = false;
        var drafts = new List<SafeVoiceDraft>();
        string[] paths;
        try { paths = Directory.GetFiles(_directory, "*.json"); }
        catch (DirectoryNotFoundException) { return drafts; }
        foreach (var path in paths)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var draft = JsonSerializer.Deserialize<SafeVoiceDraft>(stream);
                if (draft?.Scope == null || !draft.Scope.IsValid || draft.Text == null ||
                    draft.InteractionId == null || draft.Snapshot == null ||
                    !string.Equals(Path.GetFullPath(path), Path.GetFullPath(PathFor(draft.Scope)),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid saved draft");
                if (draft.Text.Length > 0) drafts.Add(draft);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or ArgumentException)
            {
                unreadable = true;
            }
        }
        return drafts;
    }

    public void Save(SafeVoiceDraft draft)
    {
        var path = PathFor(draft.Scope);
        // Never replace an unreadable or mismatched previous draft.
        var previous = Load(draft.Scope);
        if (draft.KeptPendingIds == null && previous?.KeptPendingIds != null)
            draft = draft with { KeptPendingIds = previous.KeptPendingIds };
        Directory.CreateDirectory(_directory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(draft));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
