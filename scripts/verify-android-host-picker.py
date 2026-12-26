from pathlib import Path
r=Path(__file__).resolve().parents[1]
view=(r/'src/RaayaGitDeploy.Android/DirectProjectsActivity.cs').read_text()
settings=view.split('private void HostSettings()',1)[1].split('private void HostConnectionEditor()',1)[0]
assert 'new Spinner(' not in settings, 'host selection uses an unstyled spinner (invisible in device screenshot)'
assert 'DirectHostFormPresentation.FindSelectedHost(hosts,project.ProfileId)' in settings, 'only a saved matching host may start selected'
assert 'انتخاب هاست' in settings and 'ChooseHostConnection' in settings, 'explicit native picker action missing'
assert 'هیچ اتصال هاستی ثبت نشده' in settings and 'OpenHosts("settings")' in settings, 'empty host state must guide to creation'
assert 'saveButton.Enabled=chosen is not null' in settings and 'chosen is null' in settings, 'save must not allow implicit host'
assert 'project.WithDestination(latest' in settings and 'HasSameConnection(latest,chosen.Host' in settings, 'existing target revalidation must remain'
assert 'savedTest.Visibility' in settings, 'saved destination test only visible for unchanged host selection'
picker=view.split('private void ChooseHostConnection(',1)[1].split('private void HostSettings()',1)[0]
assert 'Heading(host.DisplayName' in picker and 'DirectHostFormPresentation.ConnectionSummary(host)' in picker
assert 'انتخاب‌شده' in picker and 'onSelected(host)' in picker and 'dialog.Dismiss' in picker
print('PASS: Android project target has explicit themed host picker, empty state, selection and guarded save')
