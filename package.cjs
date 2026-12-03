const { packager } = require("@electron/packager");
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");

const source = __dirname;
const dist = path.join(source, "dist", require("./package.json").version);
const png = path.join(source, "UI", "AppIcon.png");
const runtimeVersion = "45.6.1";
const ui = new Set([
  "sypac.html", "sypac.css", "sypac.js", "desktop.js", "style.css", "runtime.css", "aa.css",
  "AppIcon.png", "ItemIcons"
]);

function excluded(file) {
  const [top, child] = file.split(/[\\/]/).filter(Boolean);
  if (!top || ["main.cjs", "bridge.cjs", "runtime.cjs", "profiles.cjs", "package.json"].includes(top)) return false;
  return top !== "UI" || (child && !ui.has(child));
}

function run(program, ...args) {
  execFileSync(program, args, { stdio: "inherit" });
}

function makeIcon(stage) {
  const set = path.join(stage, "Sypac.iconset");
  fs.mkdirSync(set);
  for (const size of [16, 32, 128, 256, 512]) {
    for (const scale of [1, 2]) {
      const suffix = scale === 2 ? "@2x" : "";
      execFileSync("sips", ["-z", String(size * scale), String(size * scale), png, "--out",
        path.join(set, `icon_${size}x${size}${suffix}.png`)]);
    }
  }
  const icon = path.join(stage, "Sypac.icns");
  run("iconutil", "-c", "icns", set, "-o", icon);
  return icon;
}

async function build() {
  const stage = fs.mkdtempSync(path.join(os.tmpdir(), "sypac-package-"));
  fs.mkdirSync(dist, { recursive: true });
  const shared = {
    dir: source, name: "Sypac", appBundleId: "local.aamarco.sypac",
    electronVersion: runtimeVersion, out: stage, asar: true, prune: false, ignore: excluded
  };
  try {
    const icon = makeIcon(stage);
    const macEngine = path.join(stage, "mac", "engine");
    const winEngine = path.join(stage, "windows", "engine");
    const engineProject = path.join(source, "Engine", "SypacEngine.csproj");
    run("dotnet", "publish", engineProject, "-c", "Release", "-r", "osx-arm64", "--self-contained", "true", "-p:DebugType=none", "-o", macEngine);
    run("dotnet", "publish", engineProject, "-c", "Release", "-r", "win-x64", "--self-contained", "true",
      "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
      "-p:EnableCompressionInSingleFile=true", "-p:DebugType=none", "-o", winEngine);
    const targets = await Promise.allSettled([
      packager({ ...shared, platform: "darwin", arch: "arm64", icon, extraResource: [macEngine] }),
      packager({ ...shared, platform: "win32", arch: "x64", extraResource: [winEngine] })
    ]);
    if (targets[0].status === "fulfilled") {
      const appBundle = path.join(targets[0].value[0], "Sypac.app");
      run("codesign", "--force", "--deep", "--sign", "-", appBundle);
      run("codesign", "--verify", "--deep", "--strict", appBundle);
      run(path.join(appBundle, "Contents", "MacOS", "Sypac"), "--verify-ui");
      const installer = path.join(stage, "dmg");
      fs.mkdirSync(installer);
      run("ditto", appBundle, path.join(installer, "Sypac.app"));
      fs.symlinkSync("/Applications", path.join(installer, "Applications"), "dir");
      const dmg = path.join(stage, "Sypac.dmg");
      run("hdiutil", "create", "-quiet", "-volname", "Sypac", "-fs", "HFS+", "-format", "UDZO", "-srcfolder", installer, dmg);
      run("hdiutil", "verify", "-quiet", dmg);
      run("ditto", appBundle, path.join(dist, "Sypac.app"));
      fs.copyFileSync(dmg, path.join(dist, "Sypac.dmg"));
    }
    if (targets[1].status === "fulfilled") {
      const windowsApp = path.join(stage, "Sypac");
      fs.renameSync(targets[1].value[0], windowsApp);
      const zip = path.join(stage, "Sypac-Windows-x64.zip");
      run("ditto", "-c", "-k", "--norsrc", "--keepParent", windowsApp, zip);
      fs.copyFileSync(zip, path.join(dist, "Sypac-Windows-x64.zip"));
    }
    const failures = targets.filter(result => result.status === "rejected");
    if (failures.length) throw new AggregateError(failures.map(result => result.reason));
  } finally {
    fs.rmSync(stage, { recursive: true, force: true });
  }
}
build().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
