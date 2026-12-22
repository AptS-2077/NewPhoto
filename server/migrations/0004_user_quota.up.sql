-- 没有 user_quotas 行的用户使用部署默认额度；管理员设定后才写入覆盖值。
CREATE TABLE user_quotas (
    user_id uuid PRIMARY KEY REFERENCES users(id),
    metering_mode text NOT NULL DEFAULT 'count' CHECK (metering_mode IN ('count','tokens')),
    count_period_limit integer NOT NULL CHECK (count_period_limit >= 0),
    count_period text NOT NULL DEFAULT 'month' CHECK (count_period IN ('month')),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by uuid REFERENCES users(id)
);
-- 当前周期的行同时是扣减、退还与管理员改额度共用的互斥锁。
CREATE TABLE quota_usage (
    user_id uuid NOT NULL REFERENCES users(id),
    metering_mode text NOT NULL DEFAULT 'count' CHECK (metering_mode IN ('count','tokens')),
    period_kind text NOT NULL CHECK (period_kind IN ('month')),
    period_start timestamptz NOT NULL,
    units_used bigint NOT NULL DEFAULT 0 CHECK (units_used >= 0),
    PRIMARY KEY (user_id, metering_mode, period_kind, period_start)
);
CREATE TABLE quota_grants (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    period_start timestamptz NOT NULL,
    amount integer NOT NULL CHECK (amount > 0),
    reason text NOT NULL CHECK (btrim(reason) <> ''),
    granted_by uuid NOT NULL REFERENCES users(id),
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX quota_grants_period ON quota_grants(user_id, period_start);

-- 为空表示该任务未扣配额（升级前的任务、管理员模型测试）。
ALTER TABLE tasks ADD COLUMN quota_period_start timestamptz;
ALTER TABLE tasks ADD COLUMN quota_refunded_at timestamptz;
