// Builds and publishes @gaetanvigner/plugin-sdk then @gaetanvigner/client (dependency order)
// to the local Verdaccio registry started by `npm run registry`. Safe to re-run:
// republishing the same version first unpublishes it from the local registry only
// (each package's publishConfig pins that, so this never touches the real npm registry).
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { readFileSync } from "node:fs";
import path from "node:path";

const repoRoot = path.dirname(path.dirname(path.dirname(fileURLToPath(import.meta.url))));
const registry = "http://127.0.0.1:4873";
const npmCmd = "npm";

const packages = [
  { dir: "packages/js/netvue-plugin-sdk", name: "@gaetanvigner/plugin-sdk" },
  { dir: "packages/js/netvue-client", name: "@gaetanvigner/client" },
];

function run(args, cwd) {
  console.log(`$ npm ${args.join(" ")}  (in ${cwd})`);
  execFileSync(npmCmd, args, { cwd, stdio: "inherit", shell: true });
}

for (const pkg of packages) {
  const cwd = path.join(repoRoot, pkg.dir);
  const version = JSON.parse(readFileSync(path.join(cwd, "package.json"), "utf8")).version;
  const spec = `${pkg.name}@${version}`;

  run(["install"], cwd);
  run(["run", "build"], cwd);

  try {
    run(["unpublish", spec, "--registry", registry, "--force"], cwd);
  } catch {
    // Nothing published yet at this version — fine.
  }

  run(["publish", "--registry", registry], cwd);
}

console.log("\nPublished to the local registry:");
for (const pkg of packages) console.log(`  ${pkg.name}`);
