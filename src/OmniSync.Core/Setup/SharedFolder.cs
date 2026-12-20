using System.Text.Json;

namespace OmniSync.Core.Setup;

/// <summary>
/// Quién puede ver una carpeta compartida: su dueño y las personas con las que se comparte. Es un permiso de
/// la aplicación, no de la nube: quien administre la cuenta de almacenamiento ve todo igualmente.
/// </summary>
public sealed record SharedFolder(int Version, string Owner, IReadOnlyList<string> Members)
{
    /// <summary>Nombre de la carpeta común, junto a las de cada persona. Ninguna persona puede llamarse así.</summary>
    public const string RootName = "Compartido";

    private const int CurrentVersion = 1;

    public static SharedFolder Create(string owner, IEnumerable<string> members)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(members);

        return new SharedFolder(CurrentVersion, owner, Clean(owner, members));
    }

    public bool IsOwner(string person) => Same(person, Owner);

    public bool IsMember(string person) => IsOwner(person) || Members.Any(m => Same(m, person));

    public SharedFolder WithMembers(IEnumerable<string> members) => this with { Members = Clean(Owner, members) };

    public SharedFolder Without(string person) => this with { Members = [.. Members.Where(m => !Same(m, person))] };

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Null si el texto no es válido: nunca se debe tratar como «sin permisos» ni sobrescribirse.</summary>
    public static SharedFolder? Parse(string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize<SharedFolder>(json);
            return read is { Version: CurrentVersion, Owner.Length: > 0, Members: not null } && read.Members.All(m => m.Length > 0)
                ? read
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> Clean(string owner, IEnumerable<string> members) =>
        [.. members.Where(m => !string.IsNullOrWhiteSpace(m) && !Same(m, owner)).DistinctBy(m => m, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
