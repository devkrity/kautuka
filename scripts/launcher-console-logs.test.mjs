import assert from "node:assert/strict";
import { mkdtempSync, rmSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { DatabaseSync } from "node:sqlite";
import { test } from "node:test";
import { createLaunchConsoleLogs } from "./launcher-console-logs.mjs";

function consoleRecord(LogLevel, Category, Message = "sample", Exception = null) {
  return JSON.stringify({ EventId: 7, LogLevel, Category, Message, Exception });
}

test("the same saved level filters all launcher services and changes live", () => {
  const directory = mkdtempSync(path.join(os.tmpdir(), "kautuka-launch-logs-"));
  try {
    const databasePath = path.join(directory, "kautuka.db");
    let time = 0;
    const format = createLaunchConsoleLogs(databasePath, () => time);
    const gateway = consoleRecord("Debug", "Kautuka.Gateway.Test");
    const manager = consoleRecord("Debug", "Kautuka.Manager.Test", "first line\nsecond line", "stack");
    const warning = consoleRecord("Warning", "Kautuka.ChannelHost.Test");
    const error = consoleRecord("Error", "Kautuka.WebHost.Test", "failed", "stack");

    assert.match(format(gateway), /^dbug:/);
    using database = new DatabaseSync(databasePath);
    database.exec("CREATE TABLE system_settings (key TEXT PRIMARY KEY, value_json TEXT)");
    const save = database.prepare("INSERT OR REPLACE INTO system_settings VALUES ('system.log_level', ?)");
    save.run(JSON.stringify("WARNING"));

    assert.equal(createLaunchConsoleLogs(databasePath)(manager), null);
    time += 250;
    assert.equal(format(gateway), null);
    assert.equal(format(manager), null);
    assert.match(format(warning), /^warn:/);
    assert.equal(format(error), "fail: Kautuka.WebHost.Test[7]\n      failed\nstack");
    assert.equal(format("unhandled process error"), "unhandled process error");
    assert.equal(format('{"provider":"starting"}'), '{"provider":"starting"}');

    save.run(JSON.stringify("ERROR"));
    time += 250;
    assert.equal(format(warning), null);
    assert.match(format(error), /^fail:/);

    save.run(JSON.stringify("NOTSET"));
    time += 250;
    assert.match(format(gateway), /^dbug:/);
    assert.match(format(manager), /first line\nsecond line\nstack$/);
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }
});
