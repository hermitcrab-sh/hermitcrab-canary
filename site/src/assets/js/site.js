// The site's one script. Everything works without it: it only picks the download that fits this machine and adds
// copy buttons to code blocks. It's loaded in <head>, without defer, so the OS is known before the first paint and
// the hero button doesn't change under the reader.

// Which install the visitor's machine wants: "macos", "windows", "linux" or "other" (a phone, a tablet, anything we
// can't tell). site.css shows each [data-os-only] element only on the systems it names; without this script, only
// the ones for "other".
function detectOs() {
  const ua = navigator.userAgent || "";
  const platform = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || "";
  // Phones and tablets first: an iPhone says "like Mac OS X" and Android says "Linux".
  if (/iPhone|iPad|iPod|Android/i.test(ua)) return "other";
  if (/^win/i.test(platform) || /Windows NT/.test(ua)) return "windows";
  // iPadOS asks for the desktop site as a Mac; its touch screen gives it away.
  if (/^mac/i.test(platform) || /Macintosh/.test(ua)) return navigator.maxTouchPoints > 1 ? "other" : "macos";
  if (/linux|CrOS/i.test(platform) || /Linux|CrOS/.test(ua)) return "linux";
  return "other";
}

document.documentElement.dataset.os = detectOs();

// A copy button on every code block. Only where the Clipboard API is available (it needs https or localhost).
function addCopyButtons() {
  if (!navigator.clipboard || !navigator.clipboard.writeText) return;

  // One live region for the whole page, so a screen reader hears "Copied" without the button's name changing.
  const status = document.createElement("span");
  status.className = "visually-hidden";
  status.setAttribute("role", "status");
  document.body.append(status);

  for (const pre of document.querySelectorAll("main pre")) {
    const block = document.createElement("div");
    block.className = "code-block";
    pre.replaceWith(block);
    block.append(pre);

    const button = document.createElement("button");
    button.type = "button";
    button.className = "copy";
    button.textContent = "copy";
    button.setAttribute("aria-label", "Copy to clipboard");
    block.append(button);

    let reset;
    button.addEventListener("click", async () => {
      const text = (pre.querySelector("code") || pre).textContent.replace(/\n+$/, "");
      let done;
      try {
        await navigator.clipboard.writeText(text);
        done = "copied";
      } catch {
        done = "can't copy";
      }
      button.textContent = done;
      button.dataset.state = done === "copied" ? "done" : "failed";
      status.textContent = done === "copied" ? "Copied to clipboard" : "Couldn't copy to the clipboard";
      clearTimeout(reset);
      reset = setTimeout(() => {
        button.textContent = "copy";
        delete button.dataset.state;
        status.textContent = "";
      }, 2000);
    });
  }
}

if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", addCopyButtons);
else addCopyButtons();
