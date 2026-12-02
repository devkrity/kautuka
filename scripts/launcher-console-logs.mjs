import { DatabaseSync } from "node:sqlite";

const logLevels = new Map([
  ["TRACE", 0], ["DEBUG", 1], ["INFORMATION", 2], ["INFO", 2],
  ["WARNING", 3], ["WARN", 3], ["ERROR", 4], ["CRITICAL", 5], ["FATAL", 5],
]);
const levelLabels = ["trce", "dbug", "info", "warn", "fail", "crit"];
const defaultLevel = logLevels.get("DEBUG");

export function createLaunchConsoleLogs(databasePath, now = () => performance.now()) {
  let minimum = defaultLevel;
  let nextRead = -Infinity;

  function refresh() {
    const time = now();
    if (time < nextRead) return;
    nextRead = time + 250;
    // The Gateway creates this database on the first launch. A missing file or a
    // busy database should neither block startup nor discard the last saved level.
    try {
      using database = new DatabaseSync(databasePath, { readOnly: true, timeout: 0 });
      const row = database.prepare("SELECT value_json FROM system_settings WHERE key = 'system.log_level'").get();
      const saved = row ? JSON.parse(row.value_json) : null;
      minimum = logLevels.get(typeof saved === "string" ? saved.toUpperCase() : "") ?? defaultLevel;
    } catch (error) {
      if (error.code !== "ERR_SQLITE_ERROR" && !(error instanceof SyntaxError)) throw error;
    }
  }

  return function format(line) {
    if (!line.startsWith("{")) return line;
    let record;
    try {
      record = JSON.parse(line);
    } catch {
      return line;
    }

    const { LogLevel, Category, Message, EventId, Exception } = record;
    const level = typeof LogLevel === "string" ? logLevels.get(LogLevel.toUpperCase()) : undefined;
    if (level === undefined || typeof Category !== "string" || typeof Message !== "string" || !Number.isInteger(EventId)) {
      return line;
    }
    refresh();
    if (level < minimum) return null;

    const detail = typeof Exception === "string" && Exception.length > 0 ? `\n${Exception}` : "";
    return `${levelLabels[level]}: ${Category}[${EventId}]\n      ${Message}${detail}`;
  };
}
