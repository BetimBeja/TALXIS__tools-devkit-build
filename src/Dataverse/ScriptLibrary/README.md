# TALXIS.DevKit.Build.Dataverse.ScriptLibrary

MSBuild integration for Dataverse web resource (JavaScript/TypeScript) projects. Automatically restores Node dependencies (auto-detected package manager - npm, pnpm, Yarn, Bun, or Rush; see [NodeDependencies.md](../../../docs/NodeDependencies.md)) and runs `npm run build` when a TypeScript project is detected, copies the compiled JS output to the build output directory, and exposes metadata targets that allow Solution projects to discover and integrate script libraries as web resources.

## Installation

```xml
<PackageReference Include="TALXIS.DevKit.Build.Dataverse.ScriptLibrary" Version="0.0.0.1" PrivateAssets="All" />
```

Or use the SDK approach:

```xml
<Project Sdk="TALXIS.DevKit.Build.Sdk/0.0.0.1">
  <PropertyGroup>
    <ProjectType>ScriptLibrary</ProjectType>
  </PropertyGroup>
</Project>
```

## Prerequisites

When `RunNodeBuild` is `true` (auto-detected from the presence of `package.json` in `TypeScriptDir`):

- **Node.js** must be available on `PATH`

The build will fail with a descriptive error if Node.js is missing; package manager resolution/validation is handled by `NodeRestore` based on what it detects.

## How It Works

The package sets `ProjectType` to `ScriptLibrary` and disables `GenerateAssemblyInfo` by default since this is not a traditional .NET assembly project.

### Build-time targets

1. **CheckScriptLibraryPrereqs** -- validates that `TypeScriptDir` exists, `package.json` is present, and `node` is on `PATH` (package manager presence is checked by `NodeRestore` itself, since it depends on what's detected).
2. **BuildTypeScript** (runs before `Build`) -- calls the shared `NodeRestore` target (auto-detected package manager) followed by `npm run build` in `TypeScriptDir`.
3. **CopyScriptLibraryMainToOutput** (runs after `Build`) -- copies the main JS file from `TypeScriptDir\build\` to the output directory.

### Integration targets

Called by `TALXIS.DevKit.Build.Dataverse.Solution` via `ProjectReference`:

- **GetProjectType** -- returns `ScriptLibrary`.
- **GetScriptLibraryOutputs** -- exposes the compiled JS file path, or every file in `WebResourceOutputDir`, for the solution to copy into `WebResources/`.
- **GetSuppressedScriptLibraryReferences** -- returns the absolute paths of `<ProjectReference>` entries marked `CompileOnly`. Solution uses this to remove those projects from the standalone deployment list (so they don't land in the solution as their own web resources when the consumer only needs their types).

## Deploying a whole output folder

By default, a project deploys one script. Set `WebResourceOutputDir` to deploy every file its build writes to a folder, such as the HTML pages, scripts and styles of a Vite build:

```xml
<PropertyGroup>
  <ProjectType>ScriptLibrary</ProjectType>
  <WebResourceOutputDir>dist</WebResourceOutputDir>
</PropertyGroup>
```

The path of a file in the folder is the name of its web resource, so relative links between the files keep working in Dataverse:

| File | Web resource | Type |
|---|---|---|
| `dist/pub_/dashboards/account.html` | `pub_/dashboards/account.html` | Webpage (HTML) |
| `dist/pub_/dashboards/account.css` | `pub_/dashboards/account.css` | Style sheet (CSS) |
| `dist/pub_/react.js` | `pub_/react.js` | Script (JScript) |

Bundler plugins that write this layout are [`@shko.online/pp-wr-vite`](https://www.npmjs.com/package/@shko.online/pp-wr-vite) for pages and [`@shko.online/pp-client-scripts`](https://www.npmjs.com/package/@shko.online/pp-client-scripts) for form scripts. [This post](https://xrm.al/blog/vite-rolldown-webresources) shows how to use them together. Turn off hashes in the file names of any other bundler: a new hash is a new web resource.

- **Prefix.** Every name must start with the `PublisherPrefix` of the solution and an underscore, otherwise the build fails. Set the same prefix in the bundler configuration.
- **File types.** The type follows from the extension: `.html`, `.htm`, `.css`, `.js`, `.xml`, `.png`, `.jpg`, `.jpeg`, `.gif`, `.xsl`, `.xslt`, `.ico` and `.svg`. Source maps (`.map`) are left out, and any other file is left out with a warning. See [Fonts, source maps and WebAssembly](#fonts-source-maps-and-webassembly) to add those.
- **Characters.** A name with anything but letters, numbers, `_`, `-`, `.` and `/` gives a warning, because Dataverse may refuse to import it.
- **Shared files.** The build fails when two projects of a solution write the same name, such as `pub_/react.js`. Keep pages that share libraries in one project.
- **Removed files.** The solution keeps the `.data.xml` and the root component of every web resource. When you rename or remove one, delete both, or packing fails with `Cannot find required file`.
- **Release builds.** Build with `-c Release` for anything you deploy. Debug builds set `NODE_ENV` to `development`, so React and other libraries are bundled in their larger development version, with source paths of your machine in the output.
- **Clean.** `dotnet clean` deletes the folder, so it must be inside `TypeScriptDir` and contain only build output.

### Fonts, source maps and WebAssembly

Dataverse has no web resource type for these files. List the extensions a project needs in `WebResourceExtraExtensions` to add them as another type:

```xml
<WebResourceExtraExtensions>woff2;wasm;map</WebResourceExtraExtensions>
```

| Extensions | Added as |
|---|---|
| `woff`, `woff2`, `ttf`, `otf`, `eot` | Style sheet (CSS) |
| `map`, `wasm` | Script (JScript) |

- Dataverse serves the files unchanged, but with the content type of their web resource type: `text/css` for fonts and `text/jscript` for source maps and `.wasm` files. `WebAssembly.instantiateStreaming` only accepts `application/wasm`, so load `.wasm` files with `WebAssembly.instantiate` and an `ArrayBuffer`, or with a loader that falls back to it.
- A source map usually contains your original source code, readable by every user who can open the web resource.
- Source maps and `.wasm` files can be large. The maximum size of a web resource is the maximum attachment size of the environment, 5 MB by default.

## Cross-ScriptLibrary references

When one ScriptLibrary project references another, the relationship is controlled by the `ScriptLibraryMode` metadata on the `<ProjectReference>`:

```xml
<ItemGroup>
  <ProjectReference Include="..\Shared\Shared.csproj">
    <ScriptLibraryMode>CompileOnly</ScriptLibraryMode>
  </ProjectReference>
</ItemGroup>
```

| Mode | Build-time effect | Runtime effect in Dataverse |
|------|---|---|
| `Separate` (default) | Both projects compile independently. | Each project is deployed as its own web resource. The consuming form must load both, with the referenced library first. |
| `CompileOnly` | The referenced project still builds (so its `.d.ts` is available for TypeScript-side `/// <reference>` resolution), but its `.js` is not deployed by this Solution. | The referenced project is **not** deployed by this Solution. The consumer assumes the library is already loaded in Dataverse via some other deployment path. |

CompileOnly removes the referenced project from the Solution's standalone-deployment list automatically.

> [!NOTE]
> `Separate` is not handled as an explicit value in the targets — the build logic only checks for `CompileOnly`. Anything else (including the literal string `Separate`, an empty value, a typo like `Compile`, or omitting the metadata entirely) falls through as the default behaviour: both projects compile independently and both deploy as their own web resources. The `Separate` keyword in this table is documentation only — there is no validation that would reject unknown values.

## MSBuild Properties

| Property | Default | Description |
|----------|---------|-------------|
| `ProjectType` | `ScriptLibrary` | Marks the project for reference discovery by Solution projects. |
| `RunNodeBuild` | Auto-detected | Set to `true` to restore Node dependencies (via `NodeRestore`) and run `npm run build`. Defaults to `true` if `package.json` exists in `TypeScriptDir`. |
| `TypeScriptDir` | `$(MSBuildProjectDirectory)` | Folder containing the Node/TypeScript project (`package.json`, sources). Relative values resolve against the project directory, so projects with the nested legacy layout set `<TypeScriptDir>TS</TypeScriptDir>` - same pattern as `SolutionRootPath` on Solution projects. |
| `WebResourceOutputDir` | _(none)_ | Folder with build output, relative to `TypeScriptDir`. When set, every file in it is deployed as a web resource instead of the main script. See [Deploying a whole output folder](#deploying-a-whole-output-folder). |
| `WebResourceExtraExtensions` | _(none)_ | Extensions of fonts, source maps and `.wasm` files to deploy from `WebResourceOutputDir`, separated by semicolons. See [Fonts, source maps and WebAssembly](#fonts-source-maps-and-webassembly). |
| `ScriptLibraryMainFile` | _(none)_ | Main script file path used by consuming targets. |
| `<ProjectReference>` metadata `ScriptLibraryMode` | `Separate` | Controls the relationship to another referenced ScriptLibrary project: `Separate` or `CompileOnly`. See [Cross-ScriptLibrary references](#cross-scriptlibrary-references). |
| `LangVersion` | `latest` | C# language version for the project. |
| `GenerateAssemblyInfo` | `false` | Disables auto-generated assembly info. |

## Related Packages

- **Depends on**: `TALXIS.DevKit.Build.Dataverse.Tasks`
- **Consumed by**: `TALXIS.DevKit.Build.Dataverse.Solution` projects via `ProjectReference`

