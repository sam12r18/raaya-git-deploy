using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private CancellationTokenSource? _testRunCancellation;
    private DispatcherTimer? _testOutputTimer;
    private bool _testOutputVisible;
    private readonly TestOutputBuffer _testOutput=new();
    private string? _testOutputProject;

    private void UpdateProjectTestSurface(IReadOnlyList<GitCommitInfo> selected)
    {
        if(QuickRunTestsButton is null)return;
        var same=_currentProject is not null&&string.Equals(_currentProject.RepositoryPath,ViewModel.RepositoryPath,StringComparison.OrdinalIgnoreCase);
        var ready=same&&selected.Count>0&&ViewModel.HistorySelectionMatches(selected)&&!HistorySelectionBusy&&!_deployClickInProgress;
        QuickRunTestsButton.IsEnabled=ready;
        if(HistoryCommitCount is null)return;
        HistoryCommitCount.Text=$"{selected.Count} selected / {ViewModel.Commits.Count} commits";
        if(!same||selected.Count==0)return;
        ProjectTestRunRecord? last=null;
        try{if(ViewModel.HeadSha is { } head)last=_currentProject!.LastTestRun(head,selected.Select(c=>c.Sha));}catch(InvalidOperationException){}
        HistoryCommitCount.Text+=$" • tests: {(last is null?"Not run":$"{last.State} (HEAD)")}";
        ToolTipService.SetToolTip(HistoryCommitCount,HistoryCommitCount.Text);
        ToolTipService.SetToolTip(QuickRunTestsButton,last is null?"Review and run local tests for the selected commits. Results refer to the current HEAD.":$"Last run: {last.Summary}\n{last.RuleName}");
    }

    private async void QuickRunTests_Click(object sender,RoutedEventArgs e)
    {
        if(HistorySelectionBusy||_deployClickInProgress||ViewModel.RepositoryPath is not {} root||_currentProject is not {} entry||entry.RepositoryPath!=root)return;
        var commits=CommitsList.SelectedItems.OfType<GitCommitInfo>().ToArray();
        if(commits.Length==0||!ViewModel.HistorySelectionMatches(commits))return;
        try
        {
            var rules=entry.ValidatedTestRules();
            if(rules.Count==0){ShowQuickNotice("Configure Test rules in Project settings before running tests.",true);QuickProjectSettings_Click(sender,e);return;}
            if(!TryBeginGitMutation("Reviewing selected commit tests…"))return;
            try
            {
                var expected=ViewModel.GetHistoryContext();
                var service=new ProjectTestService(((App)Application.Current).Services.GetRequiredService<IGitRepositoryService>(),new ProjectTestProcess());
                var approved=await ReviewTestPlanAsync(service,expected,commits.Select(c=>c.Sha).ToArray(),rules);
                if(approved is null)return;
                if(ViewModel.GetHistoryContext()!=expected||!ViewModel.HistorySelectionMatches(commits))throw new InvalidOperationException("Project or commit selection changed. Review tests again.");
                var saved=(await _projects.LoadAsync(CancellationToken.None)).Single(p=>p.RepositoryPath==root);
                if(!saved.ValidatedTestRules().Any(rule=>rule.Id==approved.Rule.Id&&rule.Fingerprint==approved.Rule.Fingerprint))throw new InvalidOperationException("Test rules changed; review again.");
                using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(30));_testRunCancellation=stop;
                _testOutputProject=root;_testOutput.Clear();TestConsoleOutput.Text="";
                TestConsoleTitle.Text=$"{approved.Rule.Name} · HEAD {expected.HeadSha[..8]}";
                TestConsoleStatus.Text=$"Running {approved.TestPaths.Count} matched file(s), {approved.Commands.Count} command(s)…";
                TestConsoleCancelButton.IsEnabled=true;
                _testOutputVisible=true;ShowTestConsole();NavigateToSection(WorkspaceSection.Terminal);
                _testOutputTimer?.Stop();_testOutputTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(125)};_testOutputTimer.Tick+=(_,_)=>FlushTestOutput();_testOutputTimer.Start();
                var result=await service.ExecuteAsync(approved,_testOutput,stop.Token);
                FlushTestOutput();TestConsoleStatus.Text=result.Summary;TestConsoleCancelButton.IsEnabled=false;
                await _projects.RecordTestRunAsync(root,result,CancellationToken.None);
                _currentProject=(await _projects.LoadAsync(CancellationToken.None)).Single(x=>x.RepositoryPath==root);
                ShowQuickNotice($"{result.RuleName}: {result.Summary}. See Terminal → Test output.",result.State!=ProjectTestState.Passed);
            }
            finally
            {
                _testRunCancellation=null;_testOutputTimer?.Stop();FlushTestOutput();TestConsoleCancelButton.IsEnabled=false;EndGitMutation();RefreshQuickProjectSurface();
            }
        }
        catch(Exception ex){TestConsoleStatus.Text=ex.Message;ShowError(ex.Message);}
    }

    private async Task<ProjectTestPlan?> ReviewTestPlanAsync(ProjectTestService service,GitRepositoryContext context,string[] commits,IReadOnlyList<ProjectTestRule> rules)
    {
        var picker=new ComboBox{Header="Test rule",ItemsSource=rules,DisplayMemberPath=nameof(ProjectTestRule.Name),HorizontalAlignment=HorizontalAlignment.Stretch};
        var whole=new CheckBox{Content="Run full configured test rule (not just changed files)"};
        var confirm=new CheckBox{Content=new TextBlock{Text="I trust this checkout and have isolated its test data, external services and credentials. Run only the reviewed commands.",TextWrapping=TextWrapping.Wrap}};
        var details=new TextBlock{Text="Select rule to preview test files and exact arguments…",TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true,FontFamily=new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),FontSize=12};
        var content=new StackPanel{Spacing=8};
        content.Children.Add(new TextBlock{Text=$"Tested checkout: {context.BranchName} @ {context.HeadSha}\nSelected commits: {string.Join(", ",commits.Select(s=>s[..Math.Min(8,s.Length)]))}\nA result describes this checked-out HEAD, not the historical versions. Test code is executable and can access local files/network; validation is not a sandbox.",TextWrapping=TextWrapping.Wrap});
        content.Children.Add(picker);content.Children.Add(whole);
        content.Children.Add(new ScrollViewer{Content=details,MaxHeight=280,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});content.Children.Add(confirm);
        var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Review local tests",Content=content,PrimaryButtonText="Run tests",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
        ProjectTestPlan? plan=null;var revision=0;var closed=false;
        void UpdateEnabled()=>dialog.IsPrimaryButtonEnabled=!closed&&plan is not null&&confirm.IsChecked==true;
        async Task PreviewAsync()
        {
            var current=++revision;plan=null;confirm.IsChecked=false;UpdateEnabled();
            if(picker.SelectedItem is not ProjectTestRule rule)return;
            details.Text="Validating checkout, test files and environment…";
            try
            {
                var prepared=await service.PrepareAsync(context,commits,rule,whole.IsChecked==true,CancellationToken.None);
                if(closed||current!=revision)return;
                plan=prepared;details.Text=$"Working directory: {prepared.Commands[0].WorkingDirectory}\n{prepared.TestPaths.Count} matched file(s) • {prepared.Commands.Count} command(s)\n\n"+
                    (rule.Runner==ProjectTestRunner.Laravel?"Guarded Laravel environment: APP_ENV=testing, SQLite :memory:, array cache/session/mail, sync queue.\n\n":rule.Runner==ProjectTestRunner.DotNet?"Runs the entire configured .NET test project; matched files explain why it was chosen. No restore.\n\n":"")+
                    string.Join("\n",prepared.TestPaths)+"\n\nCommands (argv; not a shell script):\n"+prepared.Display;
                UpdateEnabled();
            }
            catch(Exception ex){if(!closed&&current==revision)details.Text=ex.Message;}
        }
        picker.SelectionChanged+=async(_,_)=>await PreviewAsync();whole.Checked+=async(_,_)=>await PreviewAsync();whole.Unchecked+=async(_,_)=>await PreviewAsync();
        confirm.Checked+=(_,_)=>UpdateEnabled();confirm.Unchecked+=(_,_)=>UpdateEnabled();
        picker.SelectedIndex=0;
        var result=await dialog.ShowAsync();closed=true;
        return result==ContentDialogResult.Primary&&confirm.IsChecked==true?plan:null;
    }

    private void ShowTestConsole()
    {
        _testOutputVisible=true;
        TestConsolePane.Visibility=Visibility.Visible;TerminalShellPane.Visibility=Visibility.Collapsed;
        TestConsoleCancelButton.IsEnabled=_testRunCancellation is not null;
    }
    private void TestOutput_Click(object sender,RoutedEventArgs e)=>ShowTestConsole();
    private async void TestShell_Click(object sender,RoutedEventArgs e)
    {
        if(_testRunCancellation is not null)return;
        _testOutputVisible=false;TestConsolePane.Visibility=Visibility.Collapsed;TerminalShellPane.Visibility=Visibility.Visible;
        await OpenTerminalSectionAsync();
    }
    private void TestCancel_Click(object sender,RoutedEventArgs e){_testRunCancellation?.Cancel();TestConsoleCancelButton.IsEnabled=false;TestConsoleStatus.Text="Stopping the active test process…";}
    private void FlushTestOutput(){if(TestConsoleOutput is null)return;var output=_testOutput.Take();if(output is null)return;TestConsoleOutput.Text=output;TestConsoleOutput.Select(output.Length,0);}
    private void ResetTestConsoleForProject()
    {
        if(_testOutputProject is null||_testOutputProject==ViewModel.RepositoryPath)return;
        _testOutputProject=null;_testOutput.Clear();TestConsoleOutput.Text="";TestConsoleTitle.Text="Local test output";TestConsoleStatus.Text="No test run for this project in this session.";
    }
    private async void TestHistory_Click(object sender,RoutedEventArgs e)
    {
        if(ViewModel.RepositoryPath is not { } root)return;
        try
        {
            var entry=(await _projects.LoadAsync(CancellationToken.None)).SingleOrDefault(p=>p.RepositoryPath==root);
            if(ViewModel.RepositoryPath!=root)return;
            var rows=entry?.TestRuns??[];
            var text=new TextBlock{Text=rows.Count==0?"No recorded local test executions for this project.":string.Join("\n\n",rows.Take(20).Select(run=>$"{run.RuleName}: {run.Summary}\nSelected: {string.Join(", ",run.SelectedCommits.Select(s=>s[..Math.Min(8,s.Length)]))}\n{(run.FullSuite?"Full rule":"Changed tests")} · {run.TestPaths.Count} matched file(s)\n{string.Join("\n",run.Commands)}")),TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true,FontFamily=new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),FontSize=12};
            var dialog=new ContentDialog{XamlRoot=XamlRoot,Title="Project test history",Content=new ScrollViewer{MaxHeight=430,Content=text,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},CloseButtonText="Close"};await dialog.ShowAsync();
        }catch(Exception ex){ShowError(ex.Message);}
    }

    private sealed class TestOutputBuffer:IProgress<string>
    {
        private readonly object _gate=new();private readonly StringBuilder _text=new();private bool _changed;
        public void Report(string value){lock(_gate){_text.Append(string.Concat(value.Where(c=>!char.IsControl(c)||c is '\r' or '\n' or '\t')));if(_text.Length>200000)_text.Remove(0,_text.Length-200000);_changed=true;}}
        public string? Take(){lock(_gate){if(!_changed)return null;_changed=false;return _text.ToString();}}
        public void Clear(){lock(_gate){_text.Clear();_changed=true;}}
    }
}
