namespace HermitCrab.Engine.Tests.Setup;

/// <summary>The package scripts as repos drafted before the shared file had its <c>stat</c> have them: each includes the
/// shared file whatever, so chezmoi can't render one without it.</summary>
public static class OlderPackageScripts
{
    public const string Brew = """
        {{ if ne .chezmoi.os "windows" -}}
        #!/bin/sh
        # Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
        command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        status=0
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade || status=1
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "Brewfile.%s" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "Brewfile.%s" .profile) | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile.{{ .profile }}" --no-upgrade || status=1
        {{ end -}}
        exit $status
        {{ end -}}

        """;

    public const string Winget = """
        {{ if eq .chezmoi.os "windows" -}}
        # Runs again whenever the configuration changes: {{ include "configuration.dsc.yaml" | sha256sum }}
        $failed = $false
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "configuration.%s.dsc.yaml" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "configuration.%s.dsc.yaml" .profile) | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.{{ .profile }}.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ end -}}
        if ($failed) { exit 1 }
        {{ end -}}

        """;
}
