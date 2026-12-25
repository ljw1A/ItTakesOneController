namespace ItTakesOneController.Core;

/// <summary>
/// 借鉴 It Takes One 的安全存档习惯：只读复制备份《双人成行》本地存档，绝不修改或覆盖原版游戏存档。
/// </summary>
public static class SaveBackupHelper
{
    public static string GetGameSaveDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "ItTakesTwo");
    }

    public static string GetBackupRootDirectory()
    {
        return Path.Combine(AppContext.BaseDirectory, "backups");
    }

    public static (bool Success, string Message, string? BackupPath) BackupGameSaves()
    {
        string sourceDir = GetGameSaveDirectory();
        if (!Directory.Exists(sourceDir))
        {
            return (false, $"未找到本地存档目录（{sourceDir}）。请先至少启动并游玩一次游戏后再备份。", null);
        }

        try
        {
            string backupRoot = GetBackupRootDirectory();
            Directory.CreateDirectory(backupRoot);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string destDir = Path.Combine(backupRoot, $"ItTakesTwo_{stamp}");
            int fileCount = CopyDirectoryRecursive(sourceDir, destDir);

            return (true, $"已安全备份 {fileCount} 个文件到：\n{destDir}", destDir);
        }
        catch (Exception ex)
        {
            return (false, $"存档备份失败：{ex.Message}", null);
        }
    }

    private static int CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        int count = 0;

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string target = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
            count++;
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string name = Path.GetFileName(subDir);
            // 跳过体积巨大的着色器/临时缓存，只备份核心存档与配置
            if (name.Equals("Crashes", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Logs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count += CopyDirectoryRecursive(subDir, Path.Combine(destDir, name));
        }

        return count;
    }
}
