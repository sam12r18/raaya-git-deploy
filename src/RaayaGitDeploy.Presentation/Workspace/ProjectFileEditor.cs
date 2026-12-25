using System.Diagnostics;

namespace RaayaGitDeploy.Presentation.Workspace;

public sealed record ProjectCodeEditor(string Name, string ExecutablePath);

/// <summary>Open a validated local file as an argument to a known code editor, never through a shell or its file association.</summary>
public static class ProjectFileEditor
{
    public static ProjectCodeEditor? FindInstalled(bool visualStudioCodeOnly=false)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var candidates = new List<ProjectCodeEditor>();
        void Add(string name, string location, params string[] parts)
        {
            if (!string.IsNullOrEmpty(location) && Path.IsPathFullyQualified(location))
                candidates.Add(new(name, Path.Combine([location, ..parts])));
        }
        Add("Visual Studio Code", local, "Programs", "Microsoft VS Code", "Code.exe");
        Add("Visual Studio Code", programFiles, "Microsoft VS Code", "Code.exe");
        Add("Visual Studio Code", programFilesX86, "Microsoft VS Code", "Code.exe");
        Add("Cursor", local, "Programs", "cursor", "Cursor.exe");
        Add("Cursor", programFiles, "Cursor", "Cursor.exe");
        Add("Visual Studio Code Insiders", local, "Programs", "Microsoft VS Code Insiders", "Code - Insiders.exe");
        Add("Notepad++", programFiles, "Notepad++", "notepad++.exe");
        Add("Notepad++", programFilesX86, "Notepad++", "notepad++.exe");
        return candidates.FirstOrDefault(e => (!visualStudioCodeOnly || e.Name.StartsWith("Visual Studio Code",StringComparison.Ordinal)) && File.Exists(e.ExecutablePath));
    }

    public static ProcessStartInfo Prepare(string root, ProjectFileRow row, ProjectCodeEditor editor)
    {
        if (row.IsFolder) throw new InvalidOperationException("Choose a file to open in the code editor.");
        if (!Path.IsPathFullyQualified(editor.ExecutablePath) || !File.Exists(editor.ExecutablePath) ||
            !string.Equals(Path.GetExtension(editor.ExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected code editor is not available.");
        var file = ProjectFileBrowser.ValidateFile(root, row.RelativePath);
        var info = new ProcessStartInfo
        {
            FileName = editor.ExecutablePath,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(editor.ExecutablePath)!
        };
        info.ArgumentList.Add(file);
        return info;
    }
}
