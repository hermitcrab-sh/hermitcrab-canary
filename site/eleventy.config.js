import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import markdownItAnchor from "markdown-it-anchor";

// "/assets/css/site.css" -> "/assets/css/site.css?v=<hash of the file>". Assets are cached for an hour under fixed
// names, so without this a returning visitor gets a new page with the stylesheet and script from before the deploy.
// A changed file gets a new URL; an unchanged one keeps its cache.
const assetUrl = (url) => {
  const hash = createHash("sha256").update(readFileSync(`src${url}`)).digest("hex").slice(0, 10);
  return `${url}?v=${hash}`;
};

// The one-line installers are the repo's own scripts, served as /install.sh (macOS) and /install.ps1 (Windows), with
// /preview.sh and /preview.ps1, which run them for a preview build. They're copied, never forked, so the site always
// serves what the repo holds.
const installScripts = {
  "install.sh": "../install/install.sh",
  "install.ps1": "../install/install.ps1",
  "preview.sh": "../install/preview.sh",
  "preview.ps1": "../install/preview.ps1",
};

// The spec examples the recipes show: the repo's own files, which its tests check, so a page never has its own copy.
const examplesFolder = "../docs/examples/";

// Words that mean a script still installs from the old private feed. A published installer must not carry them:
// a Netlify build fails, a local build warns.
const privateFeedMarkers = /feedz\.io|HERMITCRAB_FEED_TOKEN/;

function checkInstallScripts() {
  for (const [served, script] of Object.entries(installScripts)) {
    const text = readFileSync(script, "utf8");
    if (!privateFeedMarkers.test(text)) continue;
    const message = `${script} still installs from the private feed; the site would serve it as /${served}.`;
    if (process.env.NETLIFY === "true") throw new Error(message);
    console.warn(`[site] warning: ${message}`);
  }
}

// GitHub-style heading ids, so the anchors the docs link to (#the-item-kinds) keep working.
const slugify = (s) =>
  s
    .trim()
    .toLowerCase()
    .replace(/<[^>]+>/g, "")
    .replace(/[^\p{L}\p{N}\s_-]/gu, "")
    .replace(/\s/g, "-");

export default function (eleventyConfig) {
  eleventyConfig.addPassthroughCopy({ "src/assets": "assets" });
  // Browsers ask for these at the site root by default.
  eleventyConfig.addPassthroughCopy({ "src/favicon.ico": "favicon.ico", "src/apple-touch-icon.png": "apple-touch-icon.png" });
  for (const [served, script] of Object.entries(installScripts)) {
    eleventyConfig.addPassthroughCopy({ [script]: served });
    eleventyConfig.addWatchTarget(script);
  }
  eleventyConfig.addWatchTarget(examplesFolder);
  eleventyConfig.on("eleventy.before", checkInstallScripts);
  // {% example "tailscale.yaml" %} in a page with templateEngineOverride: njk,md.
  eleventyConfig.addShortcode("example", (name) => `\`\`\`yaml\n${readFileSync(examplesFolder + name, "utf8").trimEnd()}\n\`\`\``);
  // The pages under another one in the docs' navigation: those whose front matter names it as their parent.
  eleventyConfig.addFilter("childrenOf", (docs, url) => docs.filter((d) => d.data.parent === url));
  eleventyConfig.addFilter("assetUrl", assetUrl);
  // The dev server's port: PORT when the environment sets one (read here, so it works in any shell), else 8080.
  eleventyConfig.setServerOptions({ port: Number(process.env.PORT) || 8080 });

  eleventyConfig.amendLibrary("md", (md) => {
    md.set({ typographer: false });
    md.use(markdownItAnchor, {
      slugify,
      level: [2, 3],
      permalink: markdownItAnchor.permalink.linkInsideHeader({
        symbol: "#",
        class: "anchor",
        ariaHidden: true,
      }),
    });
    // Wide tables scroll inside their own box instead of the page.
    md.renderer.rules.table_open = () => '<div class="table-wrap"><table>\n';
    md.renderer.rules.table_close = () => "</table></div>\n";
  });

  eleventyConfig.addCollection("docs", (api) =>
    api.getFilteredByTag("docs").sort((a, b) => a.data.order - b.data.order),
  );

  return {
    dir: { input: "src", output: "_site" },
    // The docs quote chezmoi templates ({{ .profile }}), so Markdown isn't run through Nunjucks unless a page asks
    // (templateEngineOverride: njk,md).
    markdownTemplateEngine: false,
    htmlTemplateEngine: "njk",
  };
}
