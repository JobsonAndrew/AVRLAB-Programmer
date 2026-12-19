namespace AvrProgrammer.Core.Models;

/// <summary>Каталог профилей МК. Сейчас включает встроенный набор; его легко расширить.</summary>
public sealed class McuDatabase
{
    private readonly Dictionary<string, McuProfile> _byId;

    public McuDatabase(IEnumerable<McuProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        var list = new List<McuProfile>();
        _byId = new Dictionary<string, McuProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (!_byId.TryAdd(profile.Id, profile))
                throw new ArgumentException($"Профиль с идентификатором «{profile.Id}» указан дважды.");
            list.Add(profile);
        }

        if (list.Count == 0)
            throw new ArgumentException("Каталог профилей пуст.", nameof(profiles));

        Profiles = list;
    }

    public IReadOnlyList<McuProfile> Profiles { get; }

    public McuProfile? Find(string? id) =>
        !string.IsNullOrWhiteSpace(id) && _byId.TryGetValue(id.Trim(), out var profile) ? profile : null;

    public McuProfile GetRequired(string? id) =>
        Find(id) ?? throw new KeyNotFoundException($"Профиль микроконтроллера «{id}» не найден.");

    public static McuDatabase Default { get; } = new(BuiltInMcuProfiles.All);
}
