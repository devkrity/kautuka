#!/usr/bin/env node
/**
 * Launch the local Kautuka native service stack (Windows, macOS, Linux).
 * Replaces the former VS Code "Debug Native Stack" compound launch config.
 *
 * Usage:
 *   node scripts/launch-kautuka.mjs            # build + start all services
 *   node scripts/launch-kautuka.mjs --skip-build
 *   node scripts/launch-kautuka.mjs --skip-build --managed-preview
 *     Reuse staged connectors and Debug binaries built with
 *     dotnet build src/Kautuka.slnx -p:BaseOutputPath=bin/mobile-managed/
 */

import { spawn } from "node:child_process";
import { appendFileSync, existsSync, mkdirSync, readdirSync } from "node:fs";
import { createConnection } from "node:net";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isUnixSocketAcceptingConnections } from "./launcher-readiness.mjs";
import { webToolsMcpbCommand } from "./launcher-web-tools.mjs";
import { canRemoveLinuxDevelopmentNacHook, removeLinuxDevelopmentNacHook, stageLinuxDevelopmentNacHook } from "./launcher-nac-hook.mjs";
import { killProcessTree } from "./launcher-process-tree.mjs";
import { createLaunchConsoleLogs } from "./launcher-console-logs.mjs";

const scriptDir = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(scriptDir, "..");
const managedPreview = process.argv.includes("--managed-preview");
const telegramDiagnosticsPath = process.argv.includes("--telegram-diagnostics")
  ? path.join(repoRoot, ".artifacts", `telegram-callback-${Date.now()}.jsonl`)
  : null;
let diagnosticLines = 0;

function captureTelegramDiagnostic(prefix, line) {
  const message = line.trim();
  if (!telegramDiagnosticsPath || diagnosticLines >= 10000 || prefix !== "ChannelHost"
    || !(message.startsWith("Telegram poll ") || message.startsWith("Telegram callback "))) return;
  try {
    mkdirSync(path.dirname(telegramDiagnosticsPath), { recursive: true });
    appendFileSync(telegramDiagnosticsPath, JSON.stringify({ observedAtUtc: new Date().toISOString(), message }) + "\n");
    diagnosticLines++;
  } catch (error) {
    diagnosticLines = 10000;
    process.stderr.write(`[launch-kautuka] Telegram diagnostic capture stopped: ${error.code ?? "write_failed"}\n`);
  }
}

// Everything except WebHost talks over a Unix socket, so readiness is the appearance of
// the socket file rather than an open port. Keep these names in step with the service
// names in KautukaHostNetworkPolicy, which decide the socket filenames.
const runtimeRoot = path.join(os.homedir(), ".kautuka", "runtime");
const socketRoot = path.join(runtimeRoot, "sockets");
const stateRoot = process.env.Kautuka__ContainerStateRoot?.trim()
  || (process.env.Kautuka__Mode?.toLowerCase() === "prod" ? "/var/lib/kautuka" : runtimeRoot);
const formatConsoleRecord = createLaunchConsoleLogs(path.resolve(stateRoot, "kautuka.db"));

const SERVICES = [
  {
    name: "CredentialsHost",
    project: "src/backend/Kautuka.CredentialsHost/Kautuka.CredentialsHost.csproj",
    readySocket: "credentialshost",
    windowsPort: 20002,
  },
  {
    name: "ChannelHost",
    project: "src/backend/Kautuka.ChannelHost/Kautuka.ChannelHost.csproj",
    readySocket: "channelhost",
    windowsPort: 20003,
  },
  {
    name: "Manager",
    project: "src/backend/Kautuka.Manager/Kautuka.Manager.csproj",
    readySocket: "manager",
    windowsPort: 20001,
  },
  {
    name: "UpdateService",
    project: "src/backend/Kautuka.UpdateService/Kautuka.UpdateService.csproj",
    readySocket: "updateservice",
    windowsPort: 20004,
  },
  {
    name: "Gateway",
    project: "src/backend/Kautuka.Gateway/Kautuka.Gateway.csproj",
    readySocket: "gateway",
    windowsPort: 20000,
  },
  {
    name: "WebHost",
    project: "src/backend/Kautuka.WebHost/Kautuka.WebHost.csproj",
    readyPort: 20229,
  },
];

function socketPathFor(service) {
  return path.join(socketRoot, service.readySocket, `${service.readySocket}.sock`);
}

/**
 * A live socket file cannot be stat'd on Windows - it is a reparse point and stat fails
 * with EACCES, which makes fs.existsSync report false for a socket that is serving.
 * Reading the directory does not stat its entries, so it sees the socket on every platform.
 */
function socketFileExists(socketPath) {
  try {
    return readdirSync(path.dirname(socketPath)).includes(path.basename(socketPath));
  } catch {
    return false;
  }
}

/** @type {{ name: string, process: import('node:child_process').ChildProcess }[]} */
const children = [];
let shuttingDown = false;
let linuxNacHookStage;

function runCommand(label, command, args, options = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(command, args, {
      cwd: options.cwd ?? repoRoot,
      stdio: "inherit",
      env: process.env,
    });

    child.on("error", reject);
    child.on("exit", (code, signal) => {
      if (code === 0) {
        resolve(undefined);
        return;
      }

      reject(
        new Error(
          `${label} failed (exit ${code ?? "null"}, signal ${signal ?? "null"})`,
        ),
      );
    });
  });
}

function prefixStream(stream, prefix, target) {
  let buffer = "";
  stream.setEncoding("utf8");

  function writeLine(line) {
    if (!line) return;
    captureTelegramDiagnostic(prefix, line);
    const display = formatConsoleRecord(line);
    if (display === null) return;
    for (const output of display.split(/\r?\n/)) {
      if (output) target.write(`[${prefix}] ${output}\n`);
    }
  }

  stream.on("data", (chunk) => {
    buffer += chunk;
    const lines = buffer.split(/\r?\n/);
    buffer = lines.pop() ?? "";

    for (const line of lines) writeLine(line);
  });

  stream.on("end", () => {
    writeLine(buffer);
  });
}

function spawnService(service) {
  const projectPath = path.join(repoRoot, service.project);
  if (!existsSync(projectPath)) {
    throw new Error(`Project not found: ${projectPath}`);
  }

  const serviceEnvironment = { ...process.env };
  serviceEnvironment.Logging__Console__FormatterName = "json";
  if (process.platform === "linux" && service.name === "Manager" && linuxNacHookStage) {
    Object.assign(serviceEnvironment, linuxNacHookStage.managerEnvironment);
  }
  const useWindowsTcp = process.platform === "win32"
    && (!serviceEnvironment.Kautuka__Transport
      || serviceEnvironment.Kautuka__Transport.toLowerCase() === "tcp");
  if (process.platform === "win32" && !serviceEnvironment.Kautuka__Transport) {
    // Use loopback TCP for the Windows native stack. It lets readiness checks prove a
    // listener is accepting connections instead of mistaking a stale Unix socket file
    // for a service that finished its (potentially long) NAC startup.
    serviceEnvironment.Kautuka__Transport = "tcp";
  }

  const child = spawn(
    "dotnet",
    [
      "run", "--no-build",
      ...(managedPreview ? ["--property:BaseOutputPath=bin/mobile-managed/"] : []),
      "--project", projectPath,
    ],
    {
      cwd: repoRoot,
      stdio: ["ignore", "pipe", "pipe"],
      env: serviceEnvironment,
      ...(process.platform !== "win32" ? { detached: true } : {}),
    },
  );

  if (!child.stdout || !child.stderr) {
    throw new Error(`Failed to capture output for ${service.name}`);
  }

  prefixStream(child.stdout, service.name, process.stdout);
  prefixStream(child.stderr, service.name, process.stderr);

  child.on("exit", (code, signal) => {
    if (shuttingDown) {
      return;
    }

    process.stderr.write(
      `[launch-kautuka] ${service.name} exited (code=${code ?? "null"}, signal=${signal ?? "null"})\n`,
    );
    void shutdown(typeof code === "number" && code !== 0 ? code : 1);
  });

  children.push({ name: service.name, process: child, useWindowsTcp });
}

// Gateway performs a bounded built-in MCP metadata bootstrap before binding.  Give
// every service the same two-minute startup ceiling so a legitimate bootstrap
// cannot race the launcher readiness check.
function waitForPort(service, timeoutMs = 120_000, useWindowsTcp = process.platform === "win32") {
  const deadline = Date.now() + timeoutMs;

  return new Promise((resolve, reject) => {
    const probe = () => {
      if (service.process.exitCode !== null) {
        reject(new Error(`${service.name} exited before becoming ready`));
        return;
      }

      if (service.readySocket && !(useWindowsTcp && service.windowsPort)) {
        const socketPath = socketPathFor(service);
        if (process.platform === "linux") {
          void isUnixSocketAcceptingConnections(socketPath).then((isReady) => {
            if (isReady) {
              resolve(undefined);
              return;
            }

            if (Date.now() >= deadline) {
              reject(new Error(`${service.name} did not accept a connection on ${socketPath} within ${timeoutMs}ms`));
              return;
            }

            setTimeout(probe, 200);
          });
          return;
        }

        // Node cannot reliably inspect live Unix socket entries on Windows. The
        // Windows native stack uses TCP above; other platforms keep the file check.
        if (socketFileExists(socketPath)) {
          resolve(undefined);
          return;
        }

        if (Date.now() >= deadline) {
          reject(new Error(`${service.name} did not create ${socketPath} within ${timeoutMs}ms`));
          return;
        }

        setTimeout(probe, 200);
        return;
      }

      const port = service.readyPort ?? (useWindowsTcp ? service.windowsPort : undefined);
      if (!port) {
        reject(new Error(`${service.name} has no configured readiness endpoint`));
        return;
      }
      const socket = createConnection({ host: "127.0.0.1", port });
      socket.setTimeout(1_000);
      socket.once("connect", () => {
        socket.destroy();
        resolve(undefined);
      });
      const retry = () => {
        socket.destroy();
        if (Date.now() >= deadline) {
          reject(new Error(`${service.name} did not listen on port ${port} within ${timeoutMs}ms`));
          return;
        }
        setTimeout(probe, 200);
      };
      socket.once("error", retry);
      socket.once("timeout", retry);
    };

    probe();
  });
}

async function shutdown(exitCode = 0) {
  if (shuttingDown) {
    return;
  }

  shuttingDown = true;
  process.stderr.write("[launch-kautuka] shutting down services...\n");

  const stoppedGroups = await Promise.all(
    children.map(async ({ name, process: child }) => {
      try {
        const stopped = await killProcessTree(child);
        if (!stopped) {
          process.stderr.write(`[launch-kautuka] ${name} process group is still present; retaining temporary NAC hook files for safety.\n`);
        }
        return stopped;
      } catch (error) {
        process.stderr.write(
          `[launch-kautuka] failed to stop ${name}: ${error instanceof Error ? error.message : String(error)}\n`,
        );
        return false;
      }
    }),
  );

  if (linuxNacHookStage && canRemoveLinuxDevelopmentNacHook(stoppedGroups)) {
    try {
      removeLinuxDevelopmentNacHook(linuxNacHookStage.directory);
    } catch (error) {
      process.stderr.write(`[launch-kautuka] failed to remove temporary NAC hook files: ${error instanceof Error ? error.message : String(error)}\n`);
    }
  }

  process.exit(exitCode);
}

async function main() {
  if (telegramDiagnosticsPath) {
    process.stdout.write(`[launch-kautuka] Telegram timing capture: ${telegramDiagnosticsPath} (up to 10000 records)\n`);
  }
  const skipBuild = process.argv.includes("--skip-build");

  if (process.platform === "linux" && process.env.CONTAINERS_CONF_OVERRIDE?.trim()) {
    throw new Error(
      "CONTAINERS_CONF_OVERRIDE is already set. The Linux development launcher needs this Podman override for its temporary NAC hook; unset it and retry.",
    );
  }

  if (managedPreview && !skipBuild) {
    throw new Error("--managed-preview requires --skip-build and prebuilt preview binaries.");
  }
  if (!skipBuild) {
    if (process.platform === "linux") {
      await runCommand("native OCI hook", "bash", ["scripts/nac/build-native-hook.sh"]);
    } else if (process.platform === "win32") {
      await runCommand("native OCI hook", "wsl.exe", ["--", "bash", "scripts/nac/build-native-hook.sh"]);
    }
    process.stdout.write("[launch-kautuka] building solution...\n");
    await runCommand("dotnet build", "dotnet", [
      "build",
      "src/Kautuka.slnx",
      "-c",
      "Debug",
    ]);

    const frontendDir = path.join(repoRoot, "src/frontend/web");
    process.stdout.write(
      "[launch-kautuka] building web assets for WebHost...\n",
    );
    await runCommand(
      "frontend build",
      "node",
      ["./node_modules/vite/bin/vite.js", "build"],
      { cwd: frontendDir },
    );
  }

  if (!managedPreview) {
    process.stdout.write("[launch-kautuka] staging Microsoft 365 mail connector...\n");
    await runCommand("stage m365 mail", "node", ["scripts/stage-m365-mail-mcpb.mjs"]);
    process.stdout.write("[launch-kautuka] staging Google mail connector...\n");
    await runCommand("stage google mail", "node", ["scripts/stage-google-mail-mcpb.mjs"]);
    process.stdout.write("[launch-kautuka] staging built-in web-tools MCP bundle...\n");
    try {
      const webToolsCommand = webToolsMcpbCommand(process.platform, repoRoot);
      await runCommand("stage built-in web-tools MCP bundle", webToolsCommand.command, webToolsCommand.args);
    } catch (error) {
      process.stderr.write(`[launch-kautuka] warning: web-tools MCP bundle staging failed; continuing with any previously staged bundle: ${error instanceof Error ? error.message : String(error)}\n`);
    }
  }

  process.stdout.write("[launch-kautuka] starting services...\n");
  if (process.platform === "darwin" &&
      (process.argv.includes("--keep-awake") || process.env.KAUTUKA_KEEP_AWAKE_ON_POWER === "1")) {
    const assertion = spawn("/usr/bin/caffeinate", ["-s", "-w", String(process.pid)], { stdio: "inherit" });
    assertion.on("error", error => process.stderr.write(`Could not enable keep-awake: ${error.message}\n`));
    assertion.on("exit", code => {
      if (!shuttingDown && code !== 0) process.stderr.write("The macOS keep-awake request ended early.\n");
    });
    assertion.unref();
  }
  if (process.platform === "linux") {
    linuxNacHookStage = stageLinuxDevelopmentNacHook(repoRoot, process.env);
    process.stdout.write("[launch-kautuka] staged isolated Linux development NAC OCI hook for Manager.\n");
  }
  for (const service of SERVICES) {
    spawnService(service);
    const child = children.at(-1);
    await waitForPort({ ...service, process: child.process }, managedPreview ? 600_000 : 120_000, child.useWindowsTcp);
    const readyOn = child.useWindowsTcp && service.windowsPort
      ? `port ${service.windowsPort}`
      : service.readySocket
        ? socketPathFor(service)
        : `port ${service.readyPort}`;
    process.stdout.write(`[launch-kautuka] ${service.name} ready on ${readyOn}.\n`);
  }

  process.stdout.write(
    "[launch-kautuka] stack running. UI (WebHost): http://localhost:20229 | "
      + "Gateway API: via WebHost /api (Gateway itself listens on a Unix socket) | Ctrl+C to stop.\n",
  );
}

process.on("SIGINT", () => {
  void shutdown(0);
});
process.on("SIGTERM", () => {
  void shutdown(0);
});

main().catch((error) => {
  process.stderr.write(
    `[launch-kautuka] ${error instanceof Error ? error.message : String(error)}\n`,
  );
  void shutdown(1);
});
