using System.Text.Json;
using System.Text.Json.Serialization;
using OhMatrix.Core.Model;
using OhMatrix.Core.State;
using OhMatrix.Infra.Logging;

namespace OhMatrix.Core.Storage;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true
)]
[JsonSerializable(typeof(Session))]
[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(Profile))]
[JsonSerializable(typeof(StoredAccounts))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class StorageJson : JsonSerializerContext;

/// <summary>Keeps one value as a JSON file, written through a temporary file so that a crash never leaves half of it.</summary>
internal static class JsonFile {
    private static readonly Logger logger = Logger.GetDefault();

    // Saves come one after the other, in the order they were asked for: two at once would write the same temporary file.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<T?> Read<T>(string path,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        if (!File.Exists(path))
            return null;
        try {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync(stream, info);
        } catch (JsonException e) {
            logger.Exception("JsonFile", e);
            // A file that cannot be read is as good as none: the person signs in again.
            return null;
        }
    }

    // After the saves that were asked for before it, off the thread of the caller.
    public static async Task Delete(string path)
    {
        await Gate.WaitAsync();
        try {
            await Task.Run(() => File.Delete(path));
        } finally {
            Gate.Release();
        }
    }

    public static async Task Write<T>(string path, T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        await Gate.WaitAsync();
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, value, info);
            File.Move(temp, path, true);
        } finally {
            Gate.Release();
        }
    }
}

/// <summary>The session in <c>session.json</c> of a data directory.</summary>
public sealed class FileSessionStore(string directory) : ISessionStore {
    private string Path => System.IO.Path.Combine(directory, "session.json");

    public Task<Session?> Load()
    {
        return JsonFile.Read(Path, StorageJson.Default.Session);
    }

    public Task Save(Session session)
    {
        return JsonFile.Write(Path, session, StorageJson.Default.Session);
    }

    public Task Clear()
    {
        return JsonFile.Delete(Path);
    }
}

/// <summary>The preferences in <c>preferences.json</c> of a data directory.</summary>
public sealed class FilePreferencesStore(string directory) : IPreferencesStore {
    private static readonly Logger logger = Logger.GetDefault();

    private string Path =>
        System.IO.Path.Combine(directory, "preferences.json");

    public async Task<Preferences> Load()
    {
        return await JsonFile.Read(Path, StorageJson.Default.Preferences) ??
               new Preferences();
    }

    /// <summary>
    /// The preferences as last saved, read at once: what has to be known before the window is opened (the backend of the window is
    /// chosen then, and the settings cannot be asked for yet).
    /// </summary>
    public Preferences ReadNow()
    {
        try {
            if (!File.Exists(Path))
                return new Preferences();
            var json = File.ReadAllText(Path);
            return System.Text.Json.JsonSerializer.Deserialize(json,
                StorageJson.Default.Preferences) ?? new Preferences();
        } catch (JsonException e) {
            logger.Exception("FilePreferencesStore", e);
            return new Preferences();
        }
    }

    public Task Save(Preferences preferences)
    {
        return JsonFile.Write(Path, preferences,
            StorageJson.Default.Preferences);
    }
}

/// <summary>The accounts in <c>accounts.json</c> of a data directory.</summary>
public sealed class FileAccountsStore(string directory) : IAccountsStore {
    private string Path => System.IO.Path.Combine(directory, "accounts.json");

    public Task<StoredAccounts?> Load()
    {
        return JsonFile.Read(Path, StorageJson.Default.StoredAccounts);
    }

    public Task Save(StoredAccounts accounts)
    {
        return JsonFile.Write(Path, accounts,
            StorageJson.Default.StoredAccounts);
    }
}

/// <summary>What was translated, in <c>translations.json</c> of a data directory: read once, kept in memory, written after each new entry.</summary>
public sealed class FileTranslationCache(string directory)
    : ITranslationCache {
    private Dictionary<string, string>? entries;

    private string Path =>
        System.IO.Path.Combine(directory, "translations.json");

    // The language and the text make the key; a line feed cannot be in a language id, so the two never run together.
    private static string Key(string text, string target)
    {
        return target + "\n" + text;
    }

    private async Task<Dictionary<string, string>> Load()
    {
        return entries ??= await JsonFile.Read(Path,
            StorageJson.Default.DictionaryStringString) ?? [];
    }

    public async Task<string?> Get(string text, string target)
    {
        return (await Load()).GetValueOrDefault(Key(text, target));
    }

    public async Task Set(string text, string target, string translation)
    {
        var all = await Load();
        all[Key(text, target)] = translation;
        // A copy: the file is written on another thread while the next entry may be added.
        await JsonFile.Write(Path, new Dictionary<string, string>(all),
            StorageJson.Default.DictionaryStringString);
    }
}
