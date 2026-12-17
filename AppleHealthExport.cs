using System.Text.Json;

namespace WalkingPad;

internal sealed record HealthExportOptions(string DriveFolder, DateTimeOffset EnabledAt)
{
    internal string Folder => Path.Combine(DriveFolder, "WalkingPad", "AppleHealth");
    internal string Inbox => Path.Combine(Folder, "Inbox");
}

internal static class AppleHealthExport
{
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    internal static async Task<int> SendAsync(string sessions, string sent, HealthExportOptions options, CancellationToken token)
    {
        if (!Directory.Exists(sessions)) return 0;
        Prepare(options);
        Directory.CreateDirectory(sent);
        int queued = 0;
        foreach (string source in Directory.EnumerateFiles(sessions, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(source), "N", out var id)) continue;
            string receipt = Path.Combine(sent, $"{id:N}.sent");
            if (File.Exists(receipt)) continue;

            var session = await ReadSessionAsync(source, token);
            if (session is null || session.Id != id || session.EndedAt < options.EnabledAt ||
                session.StartedAt == default || session.EndedAt <= session.StartedAt ||
                !double.IsFinite(session.ActiveSeconds) || session.ActiveSeconds <= 0 ||
                session.ActiveSeconds > (session.EndedAt - session.StartedAt).TotalSeconds + 1 ||
                session.Steps < 0 || session.DistanceMetres < 0) continue;

            string name = $"{id:N}.json";
            string destination = Path.Combine(options.Inbox, name);
            string archived = Path.Combine(options.Folder, "Imported", name);
            if (!File.Exists(destination) && !File.Exists(archived))
            {
                var payload = new
                {
                    schemaVersion = 1,
                    id = id.ToString("N"),
                    session.StartedAt,
                    session.EndedAt,
                    activeSeconds = session.ActiveSeconds,
                    durationMinutes = Math.Round(session.ActiveSeconds / 60, 4),
                    session.Steps,
                    session.DistanceMetres,
                    distanceKm = session.DistanceMetres / 1000m
                };
                string pending = destination + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(payload, json), token);
                    token.ThrowIfCancellationRequested();
                    File.Move(pending, destination, overwrite: false);
                    queued++;
                }
                catch (IOException) when (File.Exists(destination) || File.Exists(archived))
                {
                    // A previous attempt already deposited this session.
                }
                finally
                {
                    if (File.Exists(pending)) File.Delete(pending);
                }
            }
            await File.WriteAllTextAsync(receipt, "", token);
        }
        return queued;
    }

    internal static void Prepare(HealthExportOptions options)
    {
        // Never create a replacement for a missing or disconnected cloud root.
        if (!Directory.Exists(options.DriveFolder))
            throw new DirectoryNotFoundException("Le dossier iCloud Drive n’est pas accessible.");
        Directory.CreateDirectory(options.Inbox);
        Directory.CreateDirectory(Path.Combine(options.Folder, "Imported"));
        Directory.CreateDirectory(Path.Combine(options.Folder, "Receipts"));
    }

    private static async Task<StoredSession?> ReadSessionAsync(string path, CancellationToken token)
    {
        try
        {
            await using var file = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<StoredSession>(file, json, token);
        }
        catch (JsonException) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    private sealed record StoredSession(Guid Id, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
        double ActiveSeconds, int? Steps, int? DistanceMetres);
}
