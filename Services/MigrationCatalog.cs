using System.IO;
using DevClean.Models;

namespace DevClean.Services;

public static class MigrationCatalog
{
    public static IReadOnlyList<MigrationDefinition> Create()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var items = new List<MigrationDefinition>
        {
            new("vscode-extensions", "VS Code 已安装扩展", Path.Combine(profile, @".vscode\extensions"),
                "迁移扩展及其依赖，保留原路径；请先退出 VS Code。", new[] { "Code", "Code - Insiders" }),
            new("cursor-extensions", "Cursor 已安装扩展", Path.Combine(profile, @".cursor\extensions"),
                "迁移扩展及其依赖；请先退出 Cursor。", new[] { "Cursor" }),
            new("android-avd", "Android 模拟器数据", Path.Combine(profile, @".android\avd"),
                "包含虚拟机磁盘与快照；请先关闭 Android Studio 和所有模拟器。",
                new[] { "emulator", "qemu-system-x86_64", "qemu-system-aarch64", "studio64" }),
            new("nuget-packages", "NuGet 全局包", Path.Combine(profile, @".nuget\packages"),
                "请先停止 .NET 构建、调试与包还原。", new[] { "dotnet", "MSBuild", "nuget", "devenv" }),
            new("npm-cache", "npm 下载缓存", Path.Combine(local, "npm-cache"),
                "请先停止 npm 安装、打包和 Node.js 任务。", new[] { "node", "npm" }),
            new("pip-cache", "pip 下载缓存", Path.Combine(local, @"pip\Cache"),
                "请先退出 Python 和 pip 安装任务。", new[] { "python", "python3", "pip", "pip3" })
        };
        string huawei = Path.Combine(local, "Huawei");
        if (Directory.Exists(huawei))
        {
            foreach (string path in Directory.EnumerateDirectories(huawei, "DevEcoStudio*"))
            {
                string name = Path.GetFileName(path);
                string id = "deveco-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(name)))[..12].ToLowerInvariant();
                items.Add(new(id, name + " 本地数据", path,
                    "迁移 IDE 缓存、索引和本地历史；请先关闭 DevEco Studio。",
                    new[] { "deveco64", "devecostudio64", "DevEcoStudio", "java" }));
            }
        }
        return items;
    }
}
