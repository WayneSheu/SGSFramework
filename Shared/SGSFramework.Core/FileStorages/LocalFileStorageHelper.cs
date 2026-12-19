using Microsoft.Extensions.Configuration;

namespace SGSFramework.Core.FileStorages
{
    public class LocalFileStorageHelper<TEntity> : IFileStorageHelper<TEntity> where TEntity : class
    {
        private readonly string _rootPath;

        public LocalFileStorageHelper(IConfiguration config)
        {
            ArgumentNullException.ThrowIfNull(config);

            // 從 appsettings.json 讀取根路徑並正規化尾端分隔符，防範同前綴目錄繞過
            var configuredRoot = config["Storage:LocalRoot"] ?? @"C:\SES_Uploads";
            _rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot)) + Path.DirectorySeparatorChar;
        }

        public async Task<string> SaveAsync(Stream fileStream, string originalFileName, string? subFolder = null)
        {
            ArgumentNullException.ThrowIfNull(fileStream);
            ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);

            // 1. 自動定位路徑：Root / EntityName / YearMonth / (subFolder)
            string entityFolder = typeof(TEntity).Name;
            string dateFolder = DateTime.UtcNow.ToString("yyyyMM");

            string safeSubFolder = string.Empty;
            if (!string.IsNullOrWhiteSpace(subFolder))
            {
                safeSubFolder = subFolder.Trim().Replace('\\', '/');
                ValidateRelativeSegments(safeSubFolder);
            }

            string relativePath = string.IsNullOrEmpty(safeSubFolder)
                ? Path.Combine(entityFolder, dateFolder)
                : Path.Combine(entityFolder, dateFolder, safeSubFolder.Replace('/', Path.DirectorySeparatorChar));
            string targetDirectory = EnsureUnderRoot(relativePath);

            if (!Directory.Exists(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            // 2. 產出唯一檔名（以 Path.GetFileName 剝除目錄層級後僅取副檔名）
            string extension = Path.GetExtension(Path.GetFileName(originalFileName));
            if (extension.Contains(':', StringComparison.Ordinal) || extension.Contains("..", StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("不合法的檔案副檔名。");
            }

            string uniqueName = $"{Guid.NewGuid():N}{extension}";
            string physicalPath = EnsureUnderRoot(Path.Combine(relativePath, uniqueName));

            // 3. 寫入磁碟
            await using (var outputStream = new FileStream(physicalPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await fileStream.CopyToAsync(outputStream).ConfigureAwait(false);
            }

            // 4. 回傳連結 (存入資料庫 RawFileLink)
            return $"/{relativePath.Replace('\\', '/')}/{uniqueName}";
        }

        public string GetPhysicalPath(string link)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(link);

            // 將資料庫的 Link 轉回實體路徑並驗證未跳出根目錄
            var normalizedLink = link.Replace('\\', '/').TrimStart('/');
            ValidateRelativeSegments(normalizedLink);

            return EnsureUnderRoot(normalizedLink.Replace('/', Path.DirectorySeparatorChar));
        }

        private static void ValidateRelativeSegments(string relativePath)
        {
            if (Path.IsPathRooted(relativePath) ||
                relativePath.Contains(':', StringComparison.Ordinal) ||
                relativePath.Contains('\0'))
            {
                throw new UnauthorizedAccessException("不合法的儲存路徑。");
            }

            var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s == "." || s == ".."))
            {
                throw new UnauthorizedAccessException("不合法的儲存路徑（禁止相對目錄跳轉）。");
            }
        }

        private string EnsureUnderRoot(string relativePath)
        {
            var fullPath = Path.GetFullPath(Path.Combine(_rootPath, relativePath));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!fullPath.StartsWith(_rootPath, comparison))
            {
                throw new UnauthorizedAccessException("儲存路徑超出允許的根目錄範圍。");
            }

            return fullPath;
        }
    }
}
