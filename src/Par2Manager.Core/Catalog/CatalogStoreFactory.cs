namespace Par2Manager.Core.Catalog;

/// <summary>Thrown when a catalog database fails its integrity check.</summary>
public sealed class CatalogCorruptException(string path, string detail)
    : Exception($"Catalog {path} failed its integrity check: {detail}")
{
    public string DatabasePath { get; } = path;
}

public interface ICatalogStoreFactory
{
    /// <summary>
    /// Opens or creates the catalog at <paramref name="dbPath"/> and checks its integrity.
    /// Throws <see cref="CatalogCorruptException"/> when the check fails.
    /// </summary>
    ICatalogStore Open(string dbPath, StorageMedia media);
}

public sealed class InMemoryCatalogStoreFactory : ICatalogStoreFactory
{
    public ICatalogStore Open(string dbPath, StorageMedia media) => new InMemoryCatalogStore();
}
