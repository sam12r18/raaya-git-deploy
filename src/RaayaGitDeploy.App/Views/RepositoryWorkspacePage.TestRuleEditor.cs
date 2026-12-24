using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private sealed class TestRuleEditor
    {
        private readonly List<ProjectTestRule> _rules;
        private readonly Action? _changed;
        private readonly ComboBox _saved=new(){Header="Saved rules",HorizontalAlignment=HorizontalAlignment.Stretch,DisplayMemberPath=nameof(ProjectTestRule.Name)};
        private readonly ComboBox _runner=new(){Header="Runner",HorizontalAlignment=HorizontalAlignment.Stretch,ItemsSource=Enum.GetValues<ProjectTestRunner>()};
        private readonly TextBox _name=new(){Header="Rule name",PlaceholderText="Laravel backend"};
        private readonly TextBox _working=new(){Header="Working directory (repository-relative)",Text=".",PlaceholderText="api or ."};
        private readonly TextBox _tests=new(){Header="Test folder (relative to working directory)",Text="tests",PlaceholderText="tests"};
        private readonly TextBox _suffixes=new(){Header="Test filename suffixes (one per line)",AcceptsReturn=true,MinHeight=58,Text="Test.php"};
        private readonly TextBox _dotnet=new(){Header=".NET target (relative .csproj/.sln/.slnx)",PlaceholderText="tests/MyProject.Tests.csproj",Visibility=Visibility.Collapsed};
        private readonly TextBlock _hint=new(){TextWrapping=TextWrapping.Wrap,FontSize=12};
        private bool _loading,_dirty;
        private string? _id;
        public Expander Panel{get;}

        public TestRuleEditor(IReadOnlyList<ProjectTestRule> existing, Action? changed=null)
        {
            _changed=changed;_rules=existing.ToList();var fields=new StackPanel{Spacing=8};
            fields.Children.Add(new TextBlock{Text="Each rule runs trusted local tests only after you review and confirm the exact command. No arbitrary shell script is accepted. Laravel requires .env.testing with SQLite :memory: and no cached configuration.",TextWrapping=TextWrapping.Wrap});
            fields.Children.Add(_saved);var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
            var add=new Button{Content="New rule"};var remove=new Button{Content="Remove rule"};var apply=new Button{Content="Apply rule"};
            add.Click+=(_,_)=>{try{ApplyDraft();NewDraft();_changed?.Invoke();}catch(Exception ex){_hint.Text=ex.Message;}};
            remove.Click+=(_,_)=>{if(_id is null)return;_rules.RemoveAll(r=>r.Id==_id);NewDraft();RefreshList();_changed?.Invoke();_hint.Text="Rule removed from this draft. Save project settings to persist.";};
            buttons.Children.Add(add);buttons.Children.Add(remove);fields.Children.Add(buttons);
            foreach(var item in new FrameworkElement[]{_name,_runner,_working,_tests,_suffixes,_dotnet,apply,_hint})fields.Children.Add(item);
            apply.Click+=(_,_)=>{try{ApplyDraft(requireName:true);RefreshList();_changed?.Invoke();_hint.Text="Rule ready. Save project settings to persist.";}catch(Exception ex){_hint.Text=ex.Message;}};
            _saved.SelectionChanged+=(_,_)=>{if(_loading)return;var selected=_saved.SelectedItem as ProjectTestRule;try{ApplyDraft();RefreshList();if(selected is not null)LoadRule(_rules.SingleOrDefault(r=>r.Id==selected.Id)??selected);}catch(Exception ex){_hint.Text=ex.Message;}};
            _runner.SelectionChanged+=(_,_)=>{if(_runner.SelectedItem is not ProjectTestRunner runner)return;_dotnet.Visibility=runner==ProjectTestRunner.DotNet?Visibility.Visible:Visibility.Collapsed;if(_loading)return;_dirty=true;_changed?.Invoke();_suffixes.Text=runner switch{ProjectTestRunner.Laravel=>"Test.php",ProjectTestRunner.Node=>".test.mjs\n.test.js\n.test.cjs",_=>"Tests.cs\nTest.cs"};};
            foreach(var field in new[]{_name,_working,_tests,_suffixes,_dotnet})field.TextChanged+=(_,_)=>{if(!_loading){_dirty=true;_changed?.Invoke();}};
            Panel=new Expander{Header="Test rules",IsExpanded=false,HorizontalAlignment=HorizontalAlignment.Stretch,Content=fields};
            NewDraft();RefreshList();if(_rules.Count>0)LoadRule(_rules[0]);
        }
        private void NewDraft(){_loading=true;try{_id=null;_saved.SelectedItem=null;_name.Text="";_working.Text=".";_tests.Text="tests";_runner.SelectedItem=ProjectTestRunner.Laravel;_suffixes.Text="Test.php";_dotnet.Text="";_dirty=false;}finally{_loading=false;}}
        private void LoadRule(ProjectTestRule rule){_loading=true;try{_id=rule.Id;_saved.SelectedItem=_rules.FirstOrDefault(r=>r.Id==rule.Id);_name.Text=rule.Name;_runner.SelectedItem=rule.Runner;_working.Text=rule.WorkingDirectory;_tests.Text=rule.TestDirectory;_suffixes.Text=string.Join(Environment.NewLine,rule.Suffixes);_dotnet.Text=rule.DotNetTarget??"";_dirty=false;}finally{_loading=false;}}
        private void RefreshList(){_loading=true;try{_saved.ItemsSource=_rules.ToArray();_saved.SelectedItem=_rules.FirstOrDefault(r=>r.Id==_id);}finally{_loading=false;}}
        private void ApplyDraft(bool requireName=false)
        {
            if(!_dirty&&!requireName)return;
            // Delayed initial ComboBox/TextChanged notifications must not turn a blank default
            // placeholder into an invalid new rule when saving unrelated project settings.
            if(!requireName&&_id is null&&string.IsNullOrWhiteSpace(_name.Text)&&_working.Text.Trim()=="."&&
                _tests.Text.Trim()=="tests"&&_suffixes.Text.Trim()=="Test.php"&&string.IsNullOrWhiteSpace(_dotnet.Text)&&
                (_runner.SelectedItem is null or ProjectTestRunner.Laravel)){_dirty=false;return;}
            if(_runner.SelectedItem is not ProjectTestRunner runner)throw new InvalidOperationException("Select a test runner.");
            var rule=ProjectTestRule.Normalize(new(_id??Guid.NewGuid().ToString("N"),_name.Text,runner,_working.Text,_tests.Text,_suffixes.Text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries),_dotnet.Text));
            if(_id is null&&_rules.Count>=10)throw new InvalidOperationException("At most ten test rules per project.");
            var index=_rules.FindIndex(r=>r.Id==rule.Id);if(index>=0)_rules[index]=rule;else _rules.Add(rule);_id=rule.Id;_dirty=false;
        }
        public IReadOnlyList<ProjectTestRule> GetRules(){ApplyDraft();return _rules.ToArray();}
        public bool ValidateDraft(out string? error){try{ApplyDraft();RefreshList();error=null;return true;}catch(Exception ex){Panel.IsExpanded=true;_hint.Text=ex.Message;error=ex.Message;return false;}}
    }
}
