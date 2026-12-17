// Keep the primary link usable even when GitHub's API is unavailable.
const project = "wanxb/screen-time";
const releaseRoot = `https://github.com/${project}/releases/`;
const stableAssetName = "ScreenTime-win-x64.zip";

async function refreshRelease() {
  try {
    const response = await fetch(`https://api.github.com/repos/${project}/releases/latest`);
    if (!response.ok) return;

    const { tag_name: version, assets } = await response.json();
    if (!/^v\d+\.\d+\.\d+$/.test(version) || !Array.isArray(assets)) return;

    // Accept the portable ZIP from this repository and tag only. Older releases use a versioned filename.
    const compatibleNames = [stableAssetName, `ScreenTime-${version}-win-x64.zip`];
    const archive = compatibleNames.find(name => assets.some(asset => asset.name === name && asset.state === "uploaded"));
    if (!archive) return;

    for (const link of document.querySelectorAll("[data-download]")) {
      link.href = `${releaseRoot}download/${version}/${archive}`;
    }
    for (const label of document.querySelectorAll("[data-version]")) {
      label.textContent = version;
    }
  } catch {
    // The static download and release links remain available when version lookup fails.
  }
}

refreshRelease();
