#!/usr/bin/env bash
# Validate the macOS profile and derive just this app's keychain access group.
# The iOS profile and Xcode's get-task-allow entitlement must not be copied.
set -euo pipefail
PROFILE="$1"
DEST="$2"
security cms -D -i "$PROFILE" | /usr/bin/python3 -c '
import datetime, plistlib, sys
p = plistlib.loads(sys.stdin.buffer.read())
e = p["Entitlements"]
team = p["TeamIdentifier"][0]
app = p["ApplicationIdentifierPrefix"][0] + ".com.keeppassword.app"
if ("OSX" not in p["Platform"] or p["ExpirationDate"] <= datetime.datetime.utcnow()
    or e.get("com.apple.application-identifier") != app
    or not {app, app.split(".")[0] + ".*"}.intersection(e.get("keychain-access-groups", []))):
    sys.exit("请使用 com.keeppassword.app 有效的 Mac 钥匙串描述文件。")
with open(sys.argv[1], "wb") as f:
    plistlib.dump({"com.apple.application-identifier": app,
                   "com.apple.developer.team-identifier": team,
                   "keychain-access-groups": [app],
                   "com.apple.security.cs.allow-jit": True}, f)
print("Mac profile expires (UTC)", p["ExpirationDate"])
' "$DEST"
