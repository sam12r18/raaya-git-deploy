"""Regression guard for Android's deliberately narrow CA revocation network policy."""
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/RaayaGitDeploy.Android"
ANDROID = "{http://schemas.android.com/apk/res/android}"
EXPECTED = {
    ("c.lencr.org", "true"),
    ("ocsp.sectigo.com", "false"),
    ("ocsp.usertrust.com", "false"),
    ("ocsp.comodoca.com", "false"),
    ("crl.sectigo.com", "false"),
    ("crl.usertrust.com", "false"),
    ("crl.comodoca.com", "false"),
}

app = ET.parse(APP / "Properties/AndroidManifest.xml").getroot().find("application")
assert app is not None
assert app.get(ANDROID + "usesCleartextTraffic") == "false", "legacy/default cleartext must remain denied"
assert app.get(ANDROID + "networkSecurityConfig") == "@xml/certificate_network_security", "CA revocation policy is not linked"
policy = ET.parse(APP / "Resources/xml/certificate_network_security.xml").getroot()
assert policy.tag == "network-security-config"
assert [e.tag for e in policy] == ["base-config", "domain-config"]
base, scope = policy
assert base.attrib == {"cleartextTrafficPermitted": "false"} and not list(base)
assert scope.attrib == {"cleartextTrafficPermitted": "true"}
assert all(e.tag == "domain" and set(e.attrib) == {"includeSubdomains"} and not list(e) for e in scope)
assert len(scope) == len(EXPECTED)
actual = {(e.text.strip(), e.get("includeSubdomains")) for e in scope}
assert actual == EXPECTED, f"unexpected CA exception scope: {actual}"
adapter = (ROOT / "src/RaayaGitDeploy.Infrastructure/Deployment/FluentFtpClientAdapter.cs").read_text()
assert "client.Config.ValidateCertificateRevocation = useTls;" in adapter
assert "client.Config.ValidateAnyCertificate = false;" in adapter
assert "client.Config.DataConnectionEncryption = useTls;" in adapter
print("PASS: deny all cleartext by default; only documented CA revocation endpoints allowed; FTPS validation unchanged")
