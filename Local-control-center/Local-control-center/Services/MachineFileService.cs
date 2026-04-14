using System.Security.Cryptography;
using System.Text;

namespace LaserControl.Services
{
    public sealed class MachineFileService
    {
        private readonly StorageService _storageService;

        public MachineFileService(StorageService storageService)
        {
            _storageService = storageService;
        }

        public string StorageRoot => _storageService.MachineFilesRoot;

        public string? TryResolveAbsolutePath(string? relativeOrAbsolutePath) => _storageService.TryResolveAbsolutePath(relativeOrAbsolutePath);

        public async Task<ManagedMachineFile?> ImportFromPathAsync(string? sourcePath, string? catalogSku, int revision, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                return null;
            }

            var resolvedSourcePath = TryResolveAbsolutePath(sourcePath);
            if (string.IsNullOrWhiteSpace(resolvedSourcePath) || !File.Exists(resolvedSourcePath))
            {
                return null;
            }

            var skuSegment = SanitizePathSegment(string.IsNullOrWhiteSpace(catalogSku) ? "unlinked" : catalogSku);
            var revisionSegment = $"r{Math.Max(1, revision)}";
            var targetDirectory = Path.Combine(StorageRoot, skuSegment, revisionSegment);
            Directory.CreateDirectory(targetDirectory);

            var originalFileName = Path.GetFileName(resolvedSourcePath);
            var safeFileName = SanitizeFileName(originalFileName);

            string managedFullPath;
            if (resolvedSourcePath.StartsWith(Path.GetFullPath(StorageRoot), StringComparison.OrdinalIgnoreCase))
            {
                managedFullPath = resolvedSourcePath;
            }
            else
            {
                managedFullPath = GetAvailablePath(targetDirectory, safeFileName);
                File.Copy(resolvedSourcePath, managedFullPath, overwrite: false);
            }

            var fileHash = await ComputeSha256Async(managedFullPath, cancellationToken);
            var info = new FileInfo(managedFullPath);

            return new ManagedMachineFile
            {
                OriginalFileName = originalFileName,
                StoredRelativePath = _storageService.GetRelativePath(managedFullPath),
                FileHash = fileHash,
                FileSizeBytes = info.Length
            };
        }

        private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
        {
            await using var stream = File.OpenRead(filePath);
            using var sha = SHA256.Create();
            var hash = await sha.ComputeHashAsync(stream, cancellationToken);
            return Convert.ToHexString(hash);
        }

        private static string GetAvailablePath(string targetDirectory, string fileName)
        {
            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            var candidate = Path.Combine(targetDirectory, fileName);
            var counter = 1;

            while (File.Exists(candidate))
            {
                candidate = Path.Combine(targetDirectory, $"{fileNameWithoutExtension}_{counter}{extension}");
                counter++;
            }

            return candidate;
        }

        private static string SanitizePathSegment(string value)
        {
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(value.Length);
            foreach (var ch in value.Trim())
            {
                builder.Append(invalidCharacters.Contains(ch) ? '_' : ch);
            }

            var sanitized = builder.ToString().Trim('.', ' ');
            return string.IsNullOrWhiteSpace(sanitized) ? "unknown" : sanitized;
        }

        private static string SanitizeFileName(string fileName)
        {
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(fileName.Length);
            foreach (var ch in fileName)
            {
                builder.Append(invalidCharacters.Contains(ch) ? '_' : ch);
            }

            var sanitized = builder.ToString().Trim();
            return string.IsNullOrWhiteSpace(sanitized) ? $"machine-file-{DateTime.UtcNow:yyyyMMddHHmmss}.dat" : sanitized;
        }
    }

    public sealed class ManagedMachineFile
    {
        public string OriginalFileName { get; set; } = string.Empty;
        public string StoredRelativePath { get; set; } = string.Empty;
        public string FileHash { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
    }
}
