"""配额集成测试：独立数据库、本机服务进程和 Mock，运行条件与 extended.py 相同。"""
import concurrent.futures
import json
import os
import subprocess
import time
import urllib.request
import uuid

import acceptance as suite
import extended

ROOT = suite.ROOT
DEFAULT_LIMIT = 10
ENV = extended.ENV | {'NEWPHOTO_QUOTA_DEFAULT_COUNT': str(DEFAULT_LIMIT)}
EXECUTABLE = ROOT / 'target/debug' / ('newphoto.exe' if os.name == 'nt' else 'newphoto')
MIGRATIONS = ['0001_initial.sql', '0002_task_error.sql', '0003_image_input.up.sql']
sql = extended.sql
expect = suite.expect


def migration_round_trip(populated):
    def read(name):
        return (ROOT / 'server/migrations' / name).read_text('utf8')
    legacy = """
        INSERT INTO users(id,username,display_name,role) VALUES('00000000-0000-0000-0000-000000000001','legacy','Legacy','user');
        INSERT INTO model_configs(id,display_name,entry_format_id,upstream_model,api_base_url,capabilities)
        VALUES('00000000-0000-0000-0000-000000000002','Legacy','openai.images.generate','mock-ok','https://example.invalid','{}');
        INSERT INTO tasks(id,user_id,idempotency_key,request_hash,request,model_id,model_snapshot,entry_snapshot,registry_revision,status)
        VALUES('00000000-0000-0000-0000-000000000004','00000000-0000-0000-0000-000000000001','legacy','legacy','{}',
            '00000000-0000-0000-0000-000000000002','{}','{"operation":"generate"}',1,'succeeded');
    """ if populated else ''
    count = int(populated)
    verify = f"""
        DO $$ BEGIN
            IF (SELECT count(*) FROM tasks WHERE quota_period_start IS NULL) != {count} THEN
                RAISE EXCEPTION 'Legacy tasks must stay uncharged';
            END IF;
        END $$;
    """
    verify_reverted = f"""
        DO $$ BEGIN
            IF to_regclass('user_quotas') IS NOT NULL OR to_regclass('quota_usage') IS NOT NULL OR to_regclass('quota_grants') IS NOT NULL
                OR EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='tasks' AND column_name LIKE 'quota%')
                OR (SELECT count(*) FROM tasks) != {count} THEN
                RAISE EXCEPTION 'Quota rollback incomplete';
            END IF;
        END $$;
    """
    sql('\n'.join(['BEGIN;', *map(read, MIGRATIONS), legacy, read('0004_user_quota.up.sql'), verify, read('0004_user_quota.down.sql'), verify_reverted, 'ROLLBACK;']))


def attempt(client, body, key=None):
    return client.request('POST', '/tasks', body, {'Idempotency-Key': key or str(uuid.uuid4())})


def attempt_many(client, body, count):
    with concurrent.futures.ThreadPoolExecutor(max_workers=count) as pool:
        return list(pool.map(lambda _: attempt(client, body), range(count)))


def set_limit(admin, info, limit, expected=200, **extra):
    return admin.ok('PUT', f"/admin/users/{info['id']}/quota", {'count_period_limit': limit, **extra}, expected=expected)


def grant(admin, info, amount, reason='补偿', expected=200):
    return admin.ok('POST', f"/admin/users/{info['id']}/quota/grant", {'amount': amount, 'reason': reason}, expected=expected)


def audits(info, category):
    return [row['detail'] for row in sql('SELECT detail FROM audit_logs WHERE target=$1 AND category=$2 ORDER BY created_at', [info['id'], category])]


def task_count(info):
    return int(sql('SELECT count(*) AS total FROM tasks WHERE user_id=$1', [info['id']])[0]['total'])


def check_default(admin, model):
    client, info = suite.user(admin, 'q-default', model_ids=[model['id']])
    usage = client.ok('GET', '/usage')
    expect(usage['metering_mode'] == usage['field'] == 'count' and usage['used'] == 0 and usage['limit'] == DEFAULT_LIMIT and usage['granted'] == 0 and usage['resets_at'], usage)
    expect(len(sql('SELECT 1 FROM quota_usage WHERE user_id=$1', [info['id']])) == 1)


def check_last_unit(admin, model):
    client, info = suite.user(admin, 'q-last', model_ids=[model['id']])
    set_limit(admin, info, 1)
    results = attempt_many(client, suite.task_body(client, model), 10)
    rejected = [body for status, body in results if status == 429]
    expect(sorted(status for status, _ in results) == [202] + [429] * 9, [status for status, _ in results])
    for body in rejected:
        details = body['error']['details']
        expect(body['error']['code'] == 'QUOTA_COUNT_EXCEEDED' and details['metering_mode'] == details['field'] == 'count' and details['used'] == details['limit'] == 1 and details['resets_at'], body)
    expect(task_count(info) == 1 and client.ok('GET', '/usage')['used'] == 1)


def check_replay(admin, model):
    client, info = suite.user(admin, 'q-replay', model_ids=[model['id']])
    set_limit(admin, info, 1)
    body, key = suite.task_body(client, model), str(uuid.uuid4())
    first, second = attempt(client, body, key), attempt(client, body, key)
    expect(first[0] == second[0] == 202 and first[1]['task_id'] == second[1]['task_id'] and client.ok('GET', '/usage')['used'] == 1, second)


def check_refund(admin, model, failing, unknown):
    client, info = suite.user(admin, 'q-refund', model_ids=[model['id'], failing['id'], unknown['id']])
    suite.wait_task(client, suite.submit(client, suite.task_body(client, model)))
    failed_id = suite.submit(client, suite.task_body(client, failing))
    failed = suite.wait_task(client, failed_id)
    expect(failed['status'] == 'failed' and failed['quota_refunded_at'] and client.ok('GET', '/usage')['used'] == 1, failed)
    # 强制 Worker 再次处理同一任务，第二次失败不得重复退还。
    sql("UPDATE tasks SET status='queued',ended_at=NULL,lease_until=NULL,lease_token=NULL WHERE id=$1", [failed_id])
    expect(suite.wait_task(client, failed_id)['status'] == 'failed' and client.ok('GET', '/usage')['used'] == 1, 'refunded twice')
    task = suite.wait_task(client, suite.submit(client, suite.task_body(client, unknown)))
    expect(task['status'] == 'submission_unknown' and not task['quota_refunded_at'] and client.ok('GET', '/usage')['used'] == 2, task)


def check_period(admin, model, failing):
    client, info = suite.user(admin, 'q-period', model_ids=[model['id'], failing['id']])
    set_limit(admin, info, 2)
    grant(admin, info, 5)
    suite.wait_task(client, suite.submit(client, suite.task_body(client, model)))
    previous = "period_start=(date_trunc('month', now() AT TIME ZONE 'UTC') - interval '1 month') AT TIME ZONE 'UTC'"
    sql(f'UPDATE quota_usage SET {previous} WHERE user_id=$1', [info['id']])
    sql(f'UPDATE quota_grants SET {previous} WHERE user_id=$1', [info['id']])
    usage = client.ok('GET', '/usage')
    expect(usage['used'] == 0 and usage['granted'] == 0 and usage['limit'] == 2, usage)
    # 上周期创建、本周期才失败的任务退回上周期，不影响本周期用量。
    suite.wait_task(client, suite.submit(client, suite.task_body(client, model)))
    task_id = suite.submit(client, suite.task_body(client, failing))
    suite.wait_task(client, task_id)
    sql(f"UPDATE tasks SET quota_{previous},quota_refunded_at=NULL,status='queued',ended_at=NULL,lease_until=NULL,lease_token=NULL WHERE id=$1", [task_id])
    suite.wait_task(client, task_id)
    rows = sql('SELECT units_used::int AS used FROM quota_usage WHERE user_id=$1 ORDER BY period_start', [info['id']])
    expect([row['used'] for row in rows] == [0, 1], rows)


def check_tokens(admin, model):
    client, info = suite.user(admin, 'q-tokens', model_ids=[model['id']])
    status, body = admin.request('PUT', f"/admin/users/{info['id']}/quota", {'metering_mode': 'tokens', 'count_period_limit': 50})
    expect(status == 400 and body['error']['code'] == 'QUOTA_METERING_UNSUPPORTED' and client.ok('GET', '/usage')['limit'] == DEFAULT_LIMIT, body)
    set_limit(admin, info, 20, metering_mode='count')
    sql("UPDATE user_quotas SET metering_mode='tokens' WHERE user_id=$1", [info['id']])
    status, body = attempt(client, suite.task_body(client, model))
    expect(status == 501 and body['error']['code'] == 'QUOTA_METERING_NOT_IMPLEMENTED' and task_count(info) == 0, body)
    usage = client.ok('GET', '/usage')
    expect(usage['field'] == 'tokens' and usage['limit'] is None, usage)


def check_set_limit(admin, model):
    client, info = suite.user(admin, 'q-limit', model_ids=[model['id']])
    set_limit(admin, info, 2)
    body = suite.task_body(client, model)
    expect([attempt(client, body)[0] for _ in range(3)] == [202, 202, 429])
    error = set_limit(admin, info, 1, expected=409)['error']
    expect(error['code'] == 'QUOTA_LIMIT_BELOW_USED' and error['details']['used'] == 2 and client.ok('GET', '/usage')['limit'] == 2, error)
    updated = set_limit(admin, info, 20)
    expect(updated['used'] == 2 and updated['limit'] == 20 and attempt(client, body)[0] == 202, updated)
    expect(audits(info, 'quota.update') == [{'old_limit': DEFAULT_LIMIT, 'new_limit': 2, 'used': 0}, {'old_limit': 2, 'new_limit': 20, 'used': 2}])
    for invalid in [-1, 1.5, '5', None, 1000001]:
        set_limit(admin, info, invalid, expected=422)
    set_limit(admin, info, 20, expected=422, count_period='day')


def check_grant(admin, model):
    client, info = suite.user(admin, 'q-grant', model_ids=[model['id']])
    set_limit(admin, info, 1)
    result = grant(admin, info, 5, '补偿失败任务')
    expect(result['limit'] == 6 and result['base_limit'] == 1 and result['granted'] == 5, result)
    expect(sql('SELECT count_period_limit AS value FROM user_quotas WHERE user_id=$1', [info['id']])[0]['value'] == 1)
    expect(audits(info, 'quota.grant') == [{'amount': 5, 'reason': '补偿失败任务', 'old_limit': 1, 'new_limit': 6}])
    grant(admin, info, 0, expected=422)
    grant(admin, info, 1, '  ', expected=422)


def check_concurrent_change(admin, model):
    client, info = suite.user(admin, 'q-race', model_ids=[model['id']])
    set_limit(admin, info, 5)
    body = suite.task_body(client, model)
    with concurrent.futures.ThreadPoolExecutor(max_workers=11) as pool:
        submissions = [pool.submit(attempt, client, body) for _ in range(10)]
        change = pool.submit(set_limit, admin, info, 8)
        statuses = [future.result()[0] for future in submissions]
        change.result()
    accepted = statuses.count(202)
    usage = client.ok('GET', '/usage')
    expect(set(statuses) <= {202, 429} and 5 <= accepted <= 8 and usage['used'] == accepted == task_count(info) and usage['limit'] == 8, (statuses, usage))
    latest = audits(info, 'quota.update')[-1]
    expect(latest['old_limit'] == 5 and latest['new_limit'] == 8 and latest['used'] <= accepted, latest)


def check_period_lock(admin, model):
    """用独立事务拦住首笔扣减，验证时间取自等待之后，且改上限不能绕过用户锁。"""
    client, info = suite.user(admin, 'q-clock', model_ids=[model['id']])
    body = suite.task_body(client, model)
    # 用户尚无自定义上限或月用量。行锁不阻塞外键检查，只有真正的用户级互斥才会等待。
    locker = """
        import pg from 'pg';
        const db = new pg.Client({connectionString: process.env.TEST_DB_URL});
        await db.connect();
        try {
            await db.query('BEGIN');
            const result = await db.query('SELECT pg_backend_pid() AS pid FROM users WHERE id=$1 FOR NO KEY UPDATE', [process.env.TEST_USER]);
            console.log(result.rows[0].pid);
            for await (const chunk of process.stdin) break;
            await db.query('COMMIT');
        } finally { await db.end(); }
    """
    env = ENV | {'TEST_DB_URL': extended.DATABASE_URL, 'TEST_USER': info['id']}
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool, subprocess.Popen(
        ['node', '--input-type=module', '-e', locker], cwd=ROOT, env=env,
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
    ) as lock:
        try:
            pid = int(lock.stdout.readline())
            submit = pool.submit(attempt, client, body)
            deadline = time.monotonic() + 10
            while not sql('SELECT 1 FROM pg_stat_activity WHERE $1 = ANY(pg_blocking_pids(pid))', [pid]):
                expect(not submit.done() and time.monotonic() < deadline, 'charge bypassed user lock')
                time.sleep(.05)
            lower_bound = sql('SELECT clock_timestamp()::text AS t')[0]['t']
            change = pool.submit(set_limit, admin, info, 0, expected=409)
            while not sql("""SELECT 1 FROM pg_stat_activity WHERE datname=current_database()
                             AND wait_event_type='Lock' HAVING count(*) >= 2"""):
                expect(not change.done() and time.monotonic() < deadline, 'limit change bypassed user lock')
                time.sleep(.05)
        finally:
            lock.communicate(timeout=5)
        expect(lock.returncode == 0)
        status, result = submit.result()
        expect(status == 202, result)
        expect(change.result()['error']['details']['used'] == 1)
    rows = sql("""SELECT created_at >= $2::timestamptz AS after_wait,
                         quota_period_start = date_trunc('month',created_at,'UTC') AS same_month
                  FROM tasks WHERE id=$1""", [result['task_id'], lower_bound])
    expect(rows == [{'after_wait': True, 'same_month': True}], rows)
    expect(client.ok('GET', '/usage')['limit'] == DEFAULT_LIMIT)


def check_admin_access(admin, model):
    client, info = suite.user(admin, 'q-access', model_ids=[model['id']])
    target = f"/admin/users/{info['id']}/quota"
    expect(client.request('GET', '/admin/quotas')[0] == 403)
    expect(client.request('PUT', target, {'count_period_limit': 99})[0] == 403)
    expect(client.request('POST', target + '/grant', {'amount': 1, 'reason': 'x'})[0] == 403)
    for search in [info['username'], info['id']]:
        items = admin.ok('GET', '/admin/quotas?search=' + search)['items']
        expect(len(items) == 1 and items[0]['user_id'] == info['id'] and items[0]['quota']['limit'] == DEFAULT_LIMIT, items)
    admin.ok('PUT', f'/admin/users/{uuid.uuid4()}/quota', {'count_period_limit': 1}, expected=404)


def check_model_test_exempt(admin, model):
    before = admin.ok('GET', '/usage')['used']
    body = suite.task_body(admin, model) | {'confirm_cost': True}
    result = admin.ok('POST', f"/admin/models/{model['id']}/test", body, {'Idempotency-Key': str(uuid.uuid4())}, 202)
    task = suite.wait_task(admin, result['task_id'])
    expect(task['quota_period_start'] is None and admin.ok('GET', '/usage')['used'] == before, task)


def run():
    suite.BASE = ENV['NEWPHOTO_PUBLIC_ORIGIN']
    suite.check('QUOTA migration round trip on an empty database', lambda: migration_round_trip(False))
    suite.check('QUOTA migration round trip on a populated database', lambda: migration_round_trip(True))
    subprocess.run([str(EXECUTABLE), 'admin', 'create', '--username', 'quota-admin'], cwd=ROOT, env=ENV, check=True, capture_output=True)
    with (ROOT / '.cache/quota-server.log').open('ab') as log:
        process = subprocess.Popen([str(EXECUTABLE), 'serve'], cwd=ROOT, env=ENV, stdout=log, stderr=log)
        try:
            for _ in range(100):
                try:
                    urllib.request.urlopen(suite.BASE + '/health/ready', timeout=1).close()
                    break
                except OSError:
                    time.sleep(.1)
            admin = suite.Client().login('quota-admin', suite.PASSWORD)
            model = suite.make_model(admin, 'Quota')
            failing = suite.make_model(admin, 'Quota failing', 'mock-http-500')
            unknown = suite.make_model(admin, 'Quota unknown', 'mock-read-body')
            suite.check('QUOTA default limit and lazy usage row', lambda: check_default(admin, model))
            suite.check('QUOTA ten concurrent requests share one last unit', lambda: check_last_unit(admin, model))
            suite.check('QUOTA idempotent replay is charged once', lambda: check_replay(admin, model))
            suite.check('QUOTA only failed tasks are refunded, once', lambda: check_refund(admin, model, failing, unknown))
            suite.check('QUOTA period rollover and refund to the original period', lambda: check_period(admin, model, failing))
            suite.check('QUOTA token metering is rejected explicitly', lambda: check_tokens(admin, model))
            suite.check('QUOTA limit changes apply immediately and are audited', lambda: check_set_limit(admin, model))
            suite.check('QUOTA grants keep the base limit', lambda: check_grant(admin, model))
            suite.check('QUOTA concurrent submissions and limit change stay consistent', lambda: check_concurrent_change(admin, model))
            suite.check('QUOTA user lock precedes period selection and serializes limit changes', lambda: check_period_lock(admin, model))
            suite.check('QUOTA admin endpoints require the admin role', lambda: check_admin_access(admin, model))
            suite.check('QUOTA admin model tests are exempt', lambda: check_model_test_exempt(admin, model))
        finally:
            process.terminate()
            process.wait(timeout=10)


if __name__ == '__main__':
    sql('CREATE DATABASE ' + extended.DATABASE_NAME, database_url=extended.ORIGINAL_URL)
    try:
        run()
    finally:
        sql('DROP DATABASE ' + extended.DATABASE_NAME + ' WITH (FORCE)', database_url=extended.ORIGINAL_URL)
    print(json.dumps(suite.RESULTS, ensure_ascii=False, indent=2))
    if any(result['result'] == 'failed' for result in suite.RESULTS):
        raise SystemExit(1)
