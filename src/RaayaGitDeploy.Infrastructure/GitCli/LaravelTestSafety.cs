using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Conservative check of ordinary Laravel configuration. It is not a sandbox for arbitrary test code.</summary>
internal static class LaravelTestSafety
{
    private static readonly Dictionary<string,string> Defaults=new(StringComparer.OrdinalIgnoreCase)
    {
        ["APP_ENV"]="testing",["DB_CONNECTION"]="sqlite",["DB_DATABASE"]=":memory:",["DB_URL"]="",["DATABASE_URL"]="",["DB_HOST"]="",["DB_PORT"]="",["DB_USERNAME"]="",["DB_PASSWORD"]="",
        ["CACHE_STORE"]="array",["CACHE_DRIVER"]="array",["SESSION_DRIVER"]="array",["QUEUE_CONNECTION"]="sync",
        ["MAIL_MAILER"]="array",["BROADCAST_CONNECTION"]="log",["BROADCAST_DRIVER"]="log",["TELESCOPE_ENABLED"]="false",["PULSE_ENABLED"]="false"
    };
    internal static IReadOnlyDictionary<string,string> Environment => Defaults;
    internal static string Check(string root,string working)
    {
        var artisan=TestPath.Combine(working,"artisan");_ = TestPath.Resolve(root,artisan,false);
        var folder=TestPath.Resolve(root,working,true);
        if(File.Exists(Path.Combine(folder,"bootstrap","cache","config.php")))throw new InvalidOperationException("Laravel cached configuration exists. Clear it manually in the local test checkout before running tests.");
        var env= TestPath.Resolve(root,TestPath.Combine(working,".env.testing"),false);
        var lines=ReadBounded(env);var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in lines.Split('\n'))
        {
            var trimmed=line.Trim();if(trimmed.Length==0||trimmed.StartsWith('#'))continue;
            if(trimmed.StartsWith("export ",StringComparison.OrdinalIgnoreCase))trimmed=trimmed[7..].TrimStart();
            var eq=trimmed.IndexOf('=');if(eq<1)continue;
            var key=trimmed[..eq].Trim();var value=trimmed[(eq+1)..].Trim();
            if(value.Length>=2&&((value[0]=='\''&&value[^1]=='\'')||(value[0]=='"'&&value[^1]=='"')))value=value[1..^1];
            // Fail closed on ambiguous expansion/comments for environment keys that control safety.
            if(IsSafetyKey(key)&&(!values.TryAdd(key,value)||value.Contains('$')))throw new InvalidOperationException("Ambiguous Laravel testing configuration. Use literal, unique test-only settings.");
            if(IsSafetyKey(key))CheckSetting(key,value);
        }
        if(!values.TryGetValue("DB_CONNECTION",out var connection)||connection!="sqlite"||!values.TryGetValue("DB_DATABASE",out var database)||database!=":memory:")
            throw new InvalidOperationException(".env.testing must explicitly set DB_CONNECTION=sqlite and DB_DATABASE=:memory:.");
        var fingerprint=new StringBuilder(lines);
        foreach(var config in new[]{"phpunit.xml","phpunit.xml.dist"})
        {
            var candidate=Path.Combine(folder,config);if(!File.Exists(candidate))continue;
            var safe=TestPath.Resolve(root,TestPath.Combine(working,config),false);var xml=ReadBounded(safe);fingerprint.Append('\n').Append(xml);
            try
            {
                using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
                var document=XDocument.Load(reader);
                foreach(var element in document.Descendants().Where(e=>e.Name.LocalName is "env" or "server"))
                {
                    var name=(string?)element.Attribute("name");var value=(string?)element.Attribute("value");
                    if(name is not null&&IsSafetyKey(name))CheckSetting(name,value??"");
                }
            }
            catch(XmlException){throw new InvalidOperationException("PHPUnit config is not valid safe XML.");}
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString())));
    }
    private static string ReadBounded(string path)
    {
        using var stream=File.OpenRead(path);if(stream.Length>256*1024)throw new InvalidOperationException("Laravel test configuration is too large to validate.");
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    private static bool IsSafetyKey(string key)=>Defaults.ContainsKey(key)||key.StartsWith("DB_",StringComparison.OrdinalIgnoreCase)||key.Contains("DATABASE",StringComparison.OrdinalIgnoreCase)||key.Equals("APP_CONFIG_CACHE",StringComparison.OrdinalIgnoreCase);
    private static void CheckSetting(string key,string value)
    {
        if(Defaults.TryGetValue(key,out var expected))
        {
            if(!string.Equals(expected,value,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException($"Unsafe Laravel test setting: {key}. Use the isolated testing value, not production.");
        }
        else if(key.Equals("APP_CONFIG_CACHE",StringComparison.OrdinalIgnoreCase)||!string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Additional database or cache configuration is not supported in the safe Laravel profile: {key}.");
        // No secondary database credentials are accepted in the guarded profile.
    }
}
