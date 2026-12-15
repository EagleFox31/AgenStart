-- Raw events: kept 30 days, keyed so a resent batch changes nothing. No IP, User-Agent or header column.
CREATE TABLE IF NOT EXISTS events (
  installation_id TEXT NOT NULL,
  day TEXT NOT NULL,
  name TEXT NOT NULL,
  subject TEXT NOT NULL DEFAULT '',
  app_version TEXT NOT NULL,
  platform TEXT NOT NULL,
  os_family TEXT NOT NULL,
  architecture TEXT NOT NULL,
  profile_id TEXT,
  application_id TEXT,
  provider TEXT,
  failure_category TEXT,
  apps_succeeded INTEGER,
  apps_failed INTEGER,
  manufacturer TEXT,
  form_factor TEXT,
  ram_bucket TEXT,
  storage_kind TEXT,
  gpu_class TEXT,
  PRIMARY KEY (installation_id, day, name, subject)
);
CREATE INDEX IF NOT EXISTS events_day ON events (day);

-- Daily aggregates: no installation id, kept indefinitely.
CREATE TABLE IF NOT EXISTS daily_aggregates (
  day TEXT NOT NULL,
  metric TEXT NOT NULL,
  value TEXT NOT NULL DEFAULT '',
  events INTEGER NOT NULL,
  installations INTEGER NOT NULL,
  PRIMARY KEY (day, metric, value)
);

CREATE TABLE IF NOT EXISTS daily_downloads (
  day TEXT PRIMARY KEY,
  total INTEGER NOT NULL
);
