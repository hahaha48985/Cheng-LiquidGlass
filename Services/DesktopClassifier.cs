using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
namespace TopBar.Services;

internal static class DesktopClassifier
{
    public static readonly string[] Order = ["常用","游戏","AI 助手","学习办公","创作设计","开发工具","网络通讯","文件夹","文档资料","图片视频","工具","其他"];
    public static (string Base,string? Detail) Guess(string path,bool directory,string target="",string metadata="")
    {
        if (directory) return ("文件夹",null);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".lnk" && target.Length>2 && target[1]==':')
        {
            if (Directory.Exists(target)) return ("文件夹",null);
            ext = Path.GetExtension(target).ToLowerInvariant();
        }
        switch (ext)
        {
            case ".doc": case ".docx": case ".pdf": case ".rtf": case ".txt": case ".md": case ".odt": case ".epub": case ".mobi": case ".wps":
                return ("文档资料",ext == ".pdf" ? "PDF 文档" : null);
            case ".xls": case ".xlsx": case ".csv": case ".et": return ("文档资料","表格");
            case ".ppt": case ".pptx": case ".dps": return ("文档资料","演示文稿");
            case ".jpg": case ".jpeg": case ".gif": case ".png": case ".bmp": case ".webp": case ".heic": case ".svg": case ".avif": return ("图片视频","图片");
            case ".mp4": case ".mov": case ".mkv": case ".avi": case ".webm": case ".wmv": return ("图片视频","视频");
            case ".flac": case ".mp3": case ".ogg": case ".m4a": case ".wav": return ("图片视频","音频");
            case ".zip": case ".rar": case ".7z": case ".gz": case ".tar": case ".iso": return ("其他","压缩与镜像");
            case ".msi": case ".msix": case ".apk": return ("工具","安装包");
            case ".psd": case ".blend": case ".ai": case ".prproj": case ".fig": return ("创作设计","设计文件");
            case ".py": case ".cs": case ".js": case ".ts": case ".html": case ".cpp": case ".java": case ".json": case ".ps1": return ("开发工具","代码文件");
        }
        string key = Path.GetFileNameWithoutExtension(path) + " " + target + " " + metadata;
        bool Is(string pattern) => Regex.IsMatch(key,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if (Is(@"steam:|steamapps|epicgames|\\games\\|hollow knight|sekiro|kanade|tsukihime|极限竞速|棕色尘埃|星布谷地|米哈游|epic games|rockstar|魔法使之夜|奇游|原神|崩坏|minecraft|我的世界|wegame|riot games|battle\.net|育碧|ubisoft|(?<![a-z])steam(?![a-z])")) return ("游戏",null);
        if (Is(@"chatgpt|openai|claude|anthropic|gemini|minimax|workbuddy|deepseek|perplexity|copilot|豆包|千问|通义|元宝|kimi|grok|codex")) return ("AI 助手",null);
        if (Is(@"office|winword|excel|powerpoint|wps|notion|obsidian|adobe acrobat|微信读书|有道|anki|zotero|onenote|金山文档")) return ("学习办公",null);
        if (Is(@"blender|photoshop|illustrator|premiere|lightroom|figma|canva|剪映|达芬奇|davinci|after effects|autocad|capcut")) return ("创作设计",null);
        if (Is(@"visual studio|vs ?code|\\code\.exe|android studio|jetbrains|pycharm|github|git bash|docker|cursor|sublime|python|intellij|unity")) return ("开发工具",null);
        if (Is(@"chrome|firefox|msedge|microsoft edge|浏览器|微信|wechat|weixin|(?<![a-z])qq(?![a-z])|telegram|discord|teams|飞书|钉钉|百度网盘|clash verge")) return ("网络通讯",null);
        if (Is(@"bandizip|7-zip|winrar|酷狗|网易云音乐|播放器|wallpaper|liquidglass|控制面板")) return ("工具",null);
        if (ext == ".url") return ("网络通讯","网页收藏");
        if (ext == ".exe" && Is(@"setup|installer|安装包")) return ("工具","安装包");
        if (ext is ".exe" or ".bat" or ".cmd" or ".lnk") return ("工具",null);
        return ("其他", Regex.IsMatch(ext, @"^\.[a-z0-9]{1,8}$") ? ext[1..].ToUpperInvariant()+" 文件" : null);
    }

    public static (string Base,string? Detail) Read(string path,bool directory)
    {
        string target="", metadata="";
        if (!directory)
        {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            try
            {
                if (ext==".lnk")
                {
                    object? shell=null, shortcut=null;
                    try
                    {
                        shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                        shortcut=((dynamic)shell!).CreateShortcut(path);
                        target=((dynamic)shortcut).TargetPath ?? "";
                    }
                    finally
                    {
                        if (shortcut!=null) Marshal.ReleaseComObject(shortcut);
                        if (shell!=null) Marshal.ReleaseComObject(shell);
                    }
                }
                else if (ext==".url" && new FileInfo(path).Length<65536)
                    target=File.ReadLines(path).FirstOrDefault(l=>l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..] ?? "";
                string exe=ext==".lnk" ? target : path;
                if (exe.Length>=3 && exe[1]==':' && exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                {
                    var info=FileVersionInfo.GetVersionInfo(exe);
                    metadata=$"{info.ProductName} {info.FileDescription} {info.CompanyName}";
                }
            }
            catch(Exception) { /* Fall back to the display name. */ }
        }
        return Guess(path,directory,target,metadata);
    }
}
