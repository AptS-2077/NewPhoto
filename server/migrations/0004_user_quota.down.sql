ALTER TABLE tasks DROP COLUMN quota_refunded_at;
ALTER TABLE tasks DROP COLUMN quota_period_start;
DROP TABLE quota_grants;
DROP TABLE quota_usage;
DROP TABLE user_quotas;
