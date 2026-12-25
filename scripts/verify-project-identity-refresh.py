"""Repository identity must never transiently disappear during same-project refresh."""
from pathlib import Path
root=Path(__file__).resolve().parents[1]
vm=(root/'src/RaayaGitDeploy.Presentation/Workspace/RepositoryWorkspaceViewModel.cs').read_text()
assert 'RepositoryPath = null;' not in vm, 'Transient project identity reset triggers desktop project-initializing gate'
assert 'ClearRepositoryState(); SetRepositoryIdentity(context.RootPath);' in vm
assert 'ClearRepositoryState();\n            SetRepositoryIdentity(current.RootPath);' in vm
assert 'if (!string.Equals(RepositoryPath, root, StringComparison.OrdinalIgnoreCase)) RepositoryPath = root;' in vm
print('PASS: same-project refresh retains identity; real root transition reported once')
