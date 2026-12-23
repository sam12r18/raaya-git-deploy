# Standalone Android: server profiles and read-only connection testing

- Reuse ServerProfilePolicy, DeploymentPathMappings, JsonServerProfileStore and the established FtpRemoteTransport + FluentFtpClientAdapter, including fail-closed FTPS certificate validation and safe saved-profile pinning.
- Add a direct, platform-neutral profile coordinator around IServerProfileStore, IRemoteTransport and a separate protected password store. FTPS is default. Plain FTP must be explicitly confirmed; changing host/port/user/protocol needs a fresh password, never silent reuse. Mapping paths must stay inside the selected FTP root.
- Android private file contains non-secret server metadata only; per-profile credentials are encrypted with an Android Keystore alias/preference namespace distinct from GitHub and companion tokens.
- Native Android server management lists saved targets, permits create/edit and read-only connection testing, displays protocol/host/root/credential-present state and mapping rules. No upload or delete actions.
- Tests: create/edit validation, root containment, password reference isolation, no reuse across targets, no secret in profile, test only lists the configured root. Android platform CI and real phone/host connection remain distinct.
