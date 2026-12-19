"""Stage the existing isolated Gateway fixture without touching its source or live services."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
OFFICE = HERE.parents[1]
ROOT = OFFICE.parents[1]
TESTS = ROOT / "src" / "tests"
BASE = TESTS / "Kautuka.ApiFlowTests"
STAGE = TESTS / ".tmp-office-flow"
OUT = ROOT / "artifacts" / "office"


def stage():
    STAGE.mkdir(exist_ok=True)
    project = "Kautuka.ApiFlowTests.csproj"
    fixture = "GatewayApiFlowTests.cs"
    source = (BASE / fixture).read_text(encoding="utf-8-sig")
    replacements = [
        ('builder.Logging.ClearProviders();', '''builder.Logging.ClearProviders();
            if (Case == "approvedSingle")
            {
                builder.Logging.AddSimpleConsole();
                builder.Logging.AddFilter((category, level) => level >= LogLevel.Warning
                    || category?.Contains("ApprovalContinuation", StringComparison.Ordinal) == true);
            }'''),
        ("public sealed class GatewayApiFlowTests", "public sealed partial class GatewayApiFlowTests"),
        ("private sealed class ApiFlowFixture", "private sealed partial class ApiFlowFixture"),
        ('private const string modelName = "gemma4:e4b"', 'private static readonly string modelName = Setting("OFFICE_MODEL")'),
        ('"localhost", 11434', '"127.0.0.1", int.Parse(Setting("OFFICE_OLLAMA_PORT"))'),
        ('context = "OwnContext"', 'context = "OwnContextWithAgentFiles"'),
        ('requireMcpIds = Array.Empty<string>()', 'requireMcpIds = RequireApproval ? new[] { Connector } : Array.Empty<string>()'),
        ('userId, Path.GetTempPath(), "/workspace"', 'userId, Workspace(scopeId, userId), "/workspace"'),
        ('Task<WorkspaceMcpContainerCallResponse> CallMcpContainerToolAsync(WorkspaceMcpContainerCallRequest request, CancellationToken cancellationToken = default)\n                => throw new NotSupportedException();',
         'Task<WorkspaceMcpContainerCallResponse> CallMcpContainerToolAsync(WorkspaceMcpContainerCallRequest request, CancellationToken cancellationToken = default)\n                => OfficeCall(request, cancellationToken);'),
        ('private async Task<string> CreateSessionAsync', 'public async Task<string> CreateSessionAsync'),
    ]
    for original, replacement in replacements:
        if source.count(original) != 1:
            raise RuntimeError(f"API flow fixture changed near {original!r}")
        source = source.replace(original, replacement)
    (STAGE / fixture).write_text(source, encoding="utf-8")
    manager = "../../backend/Kautuka.Manager.RuntimeContainer"
    xml = (BASE / project).read_text().replace("</Project>", f"""
    <ItemGroup>
      <ProjectReference Include="{manager}/Kautuka.Manager.RuntimeContainer.csproj" />
    </ItemGroup>
    <PropertyGroup>
      <AssemblyName>Kautuka.IntegrationTests</AssemblyName>
    </PropertyGroup>
    </Project>""")
    (STAGE / project).write_text(xml, encoding="utf-8")
    shutil.copyfile(HERE / "OfficeFlow.cs", STAGE / "OfficeFlow.cs")
    subprocess.run(["dotnet", "build", str(STAGE), "-p:RunAnalyzers=false", "-m:2", "-v:q"], cwd=ROOT, check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", default="gemma4:12b")
    parser.add_argument("--port", type=int, default=11434)
    parser.add_argument("--run")
    parser.add_argument("--archive", help="Previously built and trusted local Kautuka Office MCPB")
    parser.add_argument("--prompts", help="Predeclared alternative prompts. Keep the first attempt separate.")
    parser.add_argument("--major-source", help="Prior downloaded revision for an isolated replay of a single major edit")
    parser.add_argument("--cases", default="docx,xlsx,pptx,pdf,pdfActions")
    parser.add_argument("--rounds", default="1,2")
    parser.add_argument("--create-only", action="store_true", help="Run only creation prompts when comparing discovery schemas")
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()
    if not args.no_build:
        stage()
    if args.run:
        if not args.run.isidentifier():
            parser.error("--run must be a unique identifier")
        destination = OUT / args.run
        destination.mkdir(parents=True)
        bundle = destination / "kautuka-office-2.0.0.mcpb"
        shutil.copyfile(args.archive or OFFICE / "artifacts" / bundle.name, bundle)
        with ZipFile(bundle) as archive:
            archive.extractall(destination / "bundle")
        shutil.copyfile(args.prompts or HERE / "prompts.json", destination / "prompts.json")
        shutil.copyfile(HERE / "Brand.json", destination / "Brand.json")
        (destination / "run.json").write_text(json.dumps(vars(args), indent=2))
        source = ""
        if args.major_source:
            supplied = Path(args.major_source).resolve(strict=True)
            if args.cases not in ("docx", "pptx", "xlsx", "pdf") or supplied.suffix.lower() != "." + args.cases:
                parser.error("--major-source requires a single matching --cases format")
            recorded = destination / "source" / supplied.name
            recorded.parent.mkdir()
            shutil.copyfile(supplied, recorded)
            source = str(recorded)
        env = dict(os.environ, OFFICE_MODEL=args.model, OFFICE_OLLAMA_PORT=str(args.port), OFFICE_MAJOR_SOURCE=source,
                   OFFICE_OUT=str(destination), OFFICE_PATH=str(OFFICE), OFFICE_CASES=args.cases,
                   OFFICE_ROUNDS=args.rounds, OFFICE_CREATE_ONLY="1" if args.create_only else "0")
        subprocess.run(["dotnet", str(STAGE / "bin/Debug/net10.0/Kautuka.IntegrationTests.dll"),
                        "-method", "Kautuka.ApiFlowTests.GatewayApiFlowTests.OfficeFlow"],
                       cwd=destination, env=env, check=True)
