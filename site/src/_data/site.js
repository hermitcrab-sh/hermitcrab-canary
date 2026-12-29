// The site's one config: every origin, link and download name the pages use comes from here.

// Where the site is served. The domain isn't decided, so this is a placeholder: change it here, or set SITE_ORIGIN
// in Netlify's environment. It's what the one-line install command names, so it must be the site's real address.
const origin = (process.env.SITE_ORIGIN || "https://hermitcrab.sh").replace(/\/+$/, "");

// The GitHub repository. Releases, source and issue links are all built from it. Until the repo is public these
// links won't resolve; nothing else needs changing when it is.
const repoUrl = "https://github.com/hermitcrab-sh/hermitcrab";

// Release assets, as the release workflow publishes them on every GitHub release.
const download = (name) => `${repoUrl}/releases/latest/download/${name}`;

// The same assets on the rolling prerelease tagged `preview`, which each preview build replaces
// (docs/releasing.md#preview-builds). releases/latest skips it, so the links above never reach it.
const previewDownload = (name) => `${repoUrl}/releases/download/preview/${name}`;

const assets = [
  { label: "macOS, Apple silicon", os: "macos", arch: "arm64", name: "hermitcrab-osx-arm64.tar.gz" },
  { label: "macOS, Intel", os: "macos", arch: "x64", name: "hermitcrab-osx-x64.tar.gz" },
  { label: "Windows, x64", os: "windows", arch: "x64", name: "hermitcrab-win-x64.zip" },
  { label: "Windows, Arm64", os: "windows", arch: "arm64", name: "hermitcrab-win-arm64.zip" },
];
const checksumsName = "SHA256SUMS";

export default {
  name: "HermitCrab",
  origin,
  description:
    "A terminal app that shows whether a machine matches its spec, and fixes what has drifted, through chezmoi, Homebrew and WinGet.",

  repoUrl,
  releasesUrl: `${repoUrl}/releases`,
  issuesUrl: `${repoUrl}/issues`,

  // The repo's LICENSE, named in the footer; null leaves the footer without one.
  license: "MIT",

  install: {
    // The repo's install/install.sh, copied to /install.sh at build time (eleventy.config.js).
    command: `curl -fsSL ${origin}/install.sh | sh`,
    scriptUrl: `${origin}/install.sh`,
  },
  installWindows: {
    // The repo's install/install.ps1, copied to /install.ps1 at build time.
    command: `irm ${origin}/install.ps1 | iex`,
    scriptUrl: `${origin}/install.ps1`,
  },

  downloads: assets.map((a) => ({ ...a, url: download(a.name) })),
  checksums: { name: checksumsName, url: download(checksumsName) },

  // Preview builds: untested builds from before a release, which the installers fetch with --preview (-Preview on
  // Windows), here through /preview.sh and /preview.ps1, which run them so. A parameter sets nothing in the window, so
  // the ordinary line installs the release again afterwards.
  preview: {
    releaseUrl: `${repoUrl}/releases/tag/preview`,
    command: `curl -fsSL ${origin}/preview.sh | sh`,
    commandWindows: `irm ${origin}/preview.ps1 | iex`,
    downloads: assets.map((a) => ({ ...a, url: previewDownload(a.name) })),
    checksums: { name: checksumsName, url: previewDownload(checksumsName) },
  },

  // Set to true once the repo is public: it already restores from nuget.org alone. Until then the build-from-source
  // steps carry a note saying the source isn't public yet.
  buildFromSourceReady: false,
};
