namespace RaayaGitDeploy.Android.Core.Direct;

/// <summary>Lightweight metadata for native file-type icons and readable change labels.</summary>
public sealed record DirectFileVisual(string TypeBadge,string TypeColor,string ChangeLabel,string LightChangeColor,string DarkChangeColor);

public static class DirectFilePresentation
{
    public static DirectFileVisual Describe(string path,string change)
    {
        var ext=Path.GetExtension(path??"").ToLowerInvariant();
        var (badge,typeColor)=ext switch
        {
            ".php"=>("PHP","#695698"), ".java"=>("JAVA","#88501F"), ".kt" or ".kts"=>("KT","#7540A7"),
            ".html" or ".htm"=>("HTML","#AD471F"), ".css" or ".scss" or ".sass"=>("CSS","#245D9C"),
            ".js" or ".mjs" or ".cjs"=>("JS","#796219"), ".jsx"=>("JSX","#276C87"),
            ".ts"=>("TS","#235C9B"), ".tsx"=>("TSX","#235C9B"), ".vue"=>("VUE","#267252"),
            ".cs"=>("C#","#7850A1"), ".py"=>("PY","#32648C"), ".sql"=>("SQL","#92522A"),
            ".json"=>("JSON","#696326"), ".xml" or ".svg"=>("XML","#9E532A"),
            ".md"=>("MD","#546475"), ".txt"=>("TXT","#546475"), ".yml" or ".yaml"=>("YAML","#626278"),
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".ico"=>("IMG","#6D538B"),
            ".zip" or ".tar" or ".gz" or ".7z"=>("ZIP","#735E32"), ".pdf"=>("PDF","#9A3D42"),
            _=>("FILE","#596577")
        };
        var (label,light,dark)=change switch
        {
            "added"=>("جدید","#176D3E","#79E1A0"),
            "modified"=>("تغییرکرده","#175DA8","#90C5FF"),
            "removed"=>("حذف شده","#A33036","#FFABB0"),
            "renamed"=>("تغییر نام","#175DA8","#90C5FF"),
            "copied"=>("کپی","#176D3E","#79E1A0"),
            _=>("نامشخص","#52647A","#AFC0D8")
        };
        return new(badge,typeColor,label,light,dark);
    }
}
