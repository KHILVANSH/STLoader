# Assumptions

1. **Target Platform**: Windows 10/11 x64 desktop environment with `.NET 8.0-windows` runtime bundled via self-contained single-file publish.
2. **No Hardcoded Credentials**: GitHub PATs or tokens never live inside the client binary or git repository. Feedback submission goes through `FeedbackEndpointUrl` (Cloudflare Worker proxy using a Cloudflare secret `GITHUB_TOKEN`) or falls back to opening the user's browser to GitHub Issues.
3. **Steam Installation**: Steam is typically at `C:\Program Files (x86)\Steam` or discovered from Windows Registry (`HKCU\Software\Valve\Steam\SteamPath` / `HKLM`), with configurable override.
4. **Documents Workspace Migration**: Existing portable files next to the executable (`config.json`, `logs/`, `backups/`, etc.) must remain readable and migrate idempotently without deleting user data if `%USERPROFILE%\Documents\STLoader` is newly initialized.
5. **WebView2 Lifecycle**: Microsoft Edge WebView2 Runtime is already installed on modern Windows 10/11 systems or prompted on first run via `PrerequisiteDialog`; WebView2 controls should initialize strictly on user video playback rather than holding idle memory at startup.
