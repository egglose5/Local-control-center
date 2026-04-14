using System;
using System.IO;

namespace LaserControl.Services
{
    public sealed class StorageService
    {
        private readonly string _baseDirectory;

        public StorageService()
        {
            _baseDirectory = AppContext.BaseDirectory;
            EnsureDirectories();
        }

        public string BaseDirectory => _baseDirectory;
        public string DataRoot => Path.Combine(_baseDirectory, "Data");
        public string MachineFilesRoot => Path.Combine(DataRoot, "MachineFiles");
        public string ProductPicturesRoot => Path.Combine(DataRoot, "ProductPictures");
        public string CatalogRoot => Path.Combine(DataRoot, "Catalog");

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(DataRoot);
            Directory.CreateDirectory(MachineFilesRoot);
            Directory.CreateDirectory(ProductPicturesRoot);
            Directory.CreateDirectory(CatalogRoot);
        }

        public string? TryResolveAbsolutePath(string? relativeOrAbsolutePath)
        {
            if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
            {
                return null;
            }

            var normalized = relativeOrAbsolutePath.Replace('/', Path.DirectorySeparatorChar);
            return Path.IsPathRooted(normalized)
                ? normalized
                : Path.GetFullPath(Path.Combine(_baseDirectory, normalized));
        }

        public string GetRelativePath(string fullPath)
        {
            return Path.GetRelativePath(_baseDirectory, fullPath).Replace('\\', '/');
        }
    }
}
