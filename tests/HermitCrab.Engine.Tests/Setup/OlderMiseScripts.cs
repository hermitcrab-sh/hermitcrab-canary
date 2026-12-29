namespace HermitCrab.Engine.Tests.Setup;

/// <summary>The Windows mise scripts earlier HermitCrabs wrote, exactly: what a repo drafted then still has. They look
/// for mise in ~\.local\bin, the later one in WinGet's Links folder too, and nowhere else.</summary>
public static class OlderMiseScripts
{
    /// <summary>The first: it ran <c>mise install</c>, and installed nothing itself.</summary>
    public const string BeforeWingetInstall = """
        {{ if eq .chezmoi.os "windows" -}}
        {{- $config := "" -}}
        {{- range $dir := list "dot_config" "private_dot_config" -}}
        {{- range $mise := list "mise" "private_mise" -}}
        {{- range $file := list "config.toml" "config.toml.tmpl" "private_config.toml" "private_config.toml.tmpl" -}}
        {{- $path := joinPath $dir $mise $file -}}
        {{- if and (not $config) (stat (joinPath $.chezmoi.sourceDir $path)) -}}{{- $config = $path -}}{{- end -}}
        {{- end -}}{{- end -}}{{- end -}}
        {{ if $config -}}
        # Runs again whenever mise's config changes: {{ if hasSuffix ".tmpl" $config }}{{ includeTemplate $config $ | sha256sum }}{{ else }}{{ include $config | sha256sum }}{{ end }}
        $ErrorActionPreference = 'Stop'
        if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
            & pwsh -NoProfile -File $PSCommandPath
            exit $LASTEXITCODE
        }
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) { $env:PATH = "$HOME\.local\bin;$env:PATH" }
        mise install
        exit $LASTEXITCODE
        {{ end -}}
        {{ end -}}

        """;

    /// <summary>The one that installs mise with <c>winget install</c>, then looks for it in WinGet's Links folder only.</summary>
    public const string LinksOnly = """
        {{ if eq .chezmoi.os "windows" -}}
        {{- $config := "" -}}
        {{- range $dir := list "dot_config" "private_dot_config" -}}
        {{- range $mise := list "mise" "private_mise" -}}
        {{- range $file := list "config.toml" "config.toml.tmpl" "private_config.toml" "private_config.toml.tmpl" -}}
        {{- $path := joinPath $dir $mise $file -}}
        {{- if and (not $config) (stat (joinPath $.chezmoi.sourceDir $path)) -}}{{- $config = $path -}}{{- end -}}
        {{- end -}}{{- end -}}{{- end -}}
        {{ if $config -}}
        # Runs again whenever mise's config changes: {{ if hasSuffix ".tmpl" $config }}{{ includeTemplate $config $ | sha256sum }}{{ else }}{{ include $config | sha256sum }}{{ end }}
        $ErrorActionPreference = 'Stop'
        if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
            & pwsh -NoProfile -File $PSCommandPath
            exit $LASTEXITCODE
        }
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) { $env:PATH = "$HOME\.local\bin;$env:LOCALAPPDATA\Microsoft\WinGet\Links;$env:PATH" }
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {
            winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            $env:PATH = "$env:LOCALAPPDATA\Microsoft\WinGet\Links;$env:PATH"
        }
        mise install
        exit $LASTEXITCODE
        {{ end -}}
        {{ end -}}

        """;
}
