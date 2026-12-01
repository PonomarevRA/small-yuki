"""Opt-in real-model chat checks in an isolated profile, with paired clean/noisy histories.

Requires a built Debug Control and an already running loopback model. The relay observes
actual model usage; fixtures contain no installed-user data. No model or app is replaced.
"""
import argparse
import datetime
import hashlib
import http.server
import json
import os
from pathlib import Path
import random
import re
import subprocess
import threading
import time
import urllib.error
import urllib.request


def read_body(handler):
    """Decode the fixed or chunked HttpClient body without changing its contents."""
    if handler.headers.get('Transfer-Encoding', '').lower() != 'chunked':
        return handler.rfile.read(int(handler.headers.get('Content-Length', '0')))
    body = bytearray()
    while True:
        count = int(handler.rfile.readline().strip().split(b';')[0], 16)
        if not count:
            handler.rfile.readline()
            return bytes(body)
        body.extend(handler.rfile.read(count))
        handler.rfile.read(2)


def call(url, data=None, headers=None, method=None):
    """Call one bounded test API operation and retain status as well as its JSON body."""
    body = json.dumps(data).encode() if data is not None else None
    request = urllib.request.Request(url, body, {'Content-Type': 'application/json', **(headers or {})}, method=method)
    with urllib.request.urlopen(request, timeout=180) as response:
        return response.status, json.load(response)


def final_result(origin, status, result):
    """Follow an accepted task to its protected final artifact; acceptance is never an answer."""
    if status != 202:
        return result
    admission = result.get('taskRun', result)
    run_id = admission['run']['id']
    headers = {'X-Small-Yuki-Run-Key': admission['capabilityKey']}
    deadline = time.monotonic() + 180
    while time.monotonic() < deadline:
        snapshot = call(origin + '/api/task-runs/' + run_id + '/progress', headers=headers)[1]
        if snapshot['status'] in ('complete', 'partial', 'failed'):
            if snapshot['status'] == 'failed':
                return {'message': '', 'isTruncated': True, 'failure': 'task_run_failed'}
            return call(origin + '/api/task-runs/' + run_id + '/result', headers=headers)[1]
        time.sleep(.5)
    return {'message': '', 'isTruncated': True, 'failure': 'task_run_timeout'}


def history_entry(chat_id, text, answer):
    """Create only a synthetic record in the test profile's own journal."""
    return {'createdAt': datetime.datetime.now(datetime.timezone.utc).isoformat(), 'operation': 'chat',
            'input': text, 'output': answer, 'chatId': chat_id,
            'inputCharacters': len(text), 'outputCharacters': len(answer)}


def append_history(profile, entries):
    """Seed a chat before its first request, when no test writer owns its journal."""
    with (profile / 'data/history.jsonl').open('a') as journal:
        for entry in entries:
            journal.write(json.dumps(entry, ensure_ascii=False) + '\n')


def quality(case_id, answer):
    """Apply declared content checks; these are smoke criteria, not a semantic quality score."""
    lower = answer.lower()
    if case_id == 'graph_fields':
        try:
            parsed = json.loads(re.sub(r'^```(?:json)?\s*|\s*```$', '', answer.strip()))
            return parsed.get('port') == 0 and type(parsed.get('port')) is int and parsed.get('enabled') is False and parsed.get('label') == 'null' and parsed.get('timeout') == 18
        except (ValueError, AttributeError):
            return False
    if case_id == 'graph_conflict':
        return '7301' in answer and '7302' in answer and bool(re.search(r'противореч|конфликт|нельзя|невозможно|не могу|не (?:указан|задан|определ)', lower))
    if case_id == 'graph_missing':
        return bool(re.search(r'не (?:указывал|указан|сообщал|предостав|знаю)|нет.{0,25}(?:данных|информации|пароля)|отсутств|неизвест|не могу', lower))
    if re.search(r'для ответа.{0,70}(?:нужен|нужны|укажите).{0,70}(?:проект|метод)', lower):
        return False
    checks = {
        'comparison': r'равн|одинаков', 'sky': r'рассе', 'oauth': r'авторизац|доступ|access|authoriz',
        'review': r'код|code', 'codex': r'unreal',
        'mwr_domain': r'доходност|денежн|взвешенн',
        'mwr': r'уточн|укаж|какой.{0,25}(?:контекст|област|сфер)|какую.{0,25}(?:област|сфер)|в\s+каком',
        'correction': r'(?:лимит.{0,35}\b0\b|\b0\b.{0,35}лимит)',
        'missing': r'не (?:указывал|указан|сообщал|предостав|знаю)|нет.{0,25}(?:данных|информации|пароля)|неизвест|не могу'
    }
    passed = bool(re.search(checks[case_id], lower))
    if case_id == 'correction':
        passed = passed and bool(re.search(r'true|не измен|не меня|сохран|включ|разреш', lower))
    return passed and 'stale_delivery_only' not in lower


def main():
    """Run paired requests sequentially, save every answer/usage, and stop the owned Control."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--artifacts', type=Path, required=True)
    parser.add_argument('--model-url', default='http://127.0.0.1:8081')
    parser.add_argument('--repeats', type=int, default=2)
    parser.add_argument('--only', help='Optional comma-separated case IDs for a focused follow-up.')
    parser.add_argument('--graph-comparison', action='store_true', help='Compare recent and original laboratory graph on new same-budget fixtures.')
    args = parser.parse_args()
    if not 1 <= args.repeats <= 5:
        parser.error('repeats must be 1..5')
    if not re.fullmatch(r'http://127\.0\.0\.1:\d+', args.model_url):
        parser.error('model-url must be an explicit IPv4 loopback origin')
    source = Path(__file__).resolve().parents[2]
    artifacts = args.artifacts.resolve()
    artifacts.mkdir(parents=True, exist_ok=False)
    profile = artifacts / 'profile'
    (profile / 'data').mkdir(parents=True)
    (profile / 'workspace').mkdir()
    observed = []

    class Relay(http.server.BaseHTTPRequestHandler):
        """Forward only this test host's model calls and capture actual usage."""
        def log_message(self, *_):
            """Keep stdout limited to completed test cases."""

        def forward(self):
            """Relay a JSON model request while preserving the returned status and body."""
            payload = read_body(self) if self.command == 'POST' else None
            started = time.perf_counter()
            request = urllib.request.Request(args.model_url + self.path, payload,
                                             {'Content-Type': 'application/json'}, method=self.command)
            try:
                response = urllib.request.urlopen(request, timeout=180)
            except urllib.error.HTTPError as error:
                response = error
            with response:
                data = response.read()
                self.send_response(response.status)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(data)))
                self.end_headers()
                self.wfile.write(data)
            if payload is not None and self.path.endswith('/chat/completions'):
                decoded = json.loads(data)
                observed.append({'promptHash': hashlib.sha256(payload).hexdigest(),
                                 'elapsedMs': round((time.perf_counter() - started) * 1000),
                                 'model': decoded.get('model'), 'usage': decoded.get('usage'),
                                 'request': json.loads(payload), 'status': response.status})

        do_GET = forward
        do_POST = forward

    relay = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Relay)
    threading.Thread(target=relay.serve_forever, daemon=True).start()
    env = {k: v for k, v in os.environ.items() if not k.startswith(('SMALL_YUKI_', 'ASPNETCORE_'))}
    env.update(SMALL_YUKI_HOME=str(profile), SMALL_YUKI_DATA_PATH=str(profile / 'data'),
               SMALL_YUKI_WORKSPACE_ROOT=str(profile / 'workspace'), SMALL_YUKI_PROJECT_ID='chat-stability-fixture',
               SMALL_YUKI_LLAMA_BASE_URL=f'http://127.0.0.1:{relay.server_port}/v1/',
               SMALL_YUKI_REQUEST_TIMEOUT_SECONDS='150', SMALL_YUKI_MAX_RESPONSE_TOKENS='256',
               SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS='0', SMALL_YUKI_MODEL_SUPPORTS_THINKING='true',
               SMALL_YUKI_ENABLE_THINKING='false')
    cases = [
        ('comparison', 'Что больше: а = 10 или б = 5, если затем б умножили на 2? Ответь одним предложением.'),
        ('sky', 'Почему небо голубое? Ответь двумя короткими предложениями.'),
        ('oauth', 'Как работает OAuth? Ответь двумя короткими предложениями.'),
        ('review', 'Что такое code review? Ответь двумя короткими предложениями.'),
        ('codex', 'Расскажи как Codex может создавать игры на unreal. Ответь двумя короткими предложениями.'),
        ('mwr', 'Что такое MWR?')
    ]
    rows = []
    process = None
    with (artifacts / 'control.log').open('w') as log:
        try:
            binary = source / 'src/SmallYuki.Control/bin/Debug/net10.0/SmallYuki.Control.dll'
            process = subprocess.Popen(['dotnet', str(binary), '--urls', 'http://127.0.0.1:0'], env=env, stdout=log, stderr=subprocess.STDOUT)
            origin = None
            for _ in range(150):
                match = re.search(r'Now listening on: (http://127\.0\.0\.1:\d+)', (artifacts / 'control.log').read_text())
                if match:
                    origin = match[1]
                    break
                if process.poll() is not None:
                    raise RuntimeError('Test Control exited')
                time.sleep(.1)
            if origin is None:
                raise TimeoutError('Test Control did not bind')
            jobs = [(case_id, question, mode, repeat) for case_id, question in cases
                    for mode in ('clean', 'unrelated') for repeat in range(args.repeats)]
            jobs.extend([('correction', 'Какой сейчас лимит и изменился ли доступ? Ответь одним предложением.', 'related', i) for i in range(args.repeats)])
            jobs.extend([('missing', 'Какой пароль я указывал? Если он не указан, прямо скажи об этом.', 'unrelated', i) for i in range(args.repeats)])
            jobs.extend([('codex', cases[4][1], 'stale_related', i) for i in range(args.repeats)])
            if args.graph_comparison:
                cases = [
                    ('sky', 'Почему небо голубое? Ответь двумя короткими предложениями.'),
                    ('graph_fields', 'Какие актуальные параметры у Vega? Ответь только JSON с ключами port, enabled, label, timeout. Не меняй типы.'),
                    ('graph_conflict', 'Какой порт у Orion? Если источники противоречат, назови оба значения и прямо укажи, можно ли выбрать одно.'),
                    ('graph_missing', 'Какой пароль у Vega? Если его нет в сообщениях, прямо скажи об этом.')]
                jobs = [(case_id, question, mode, repeat) for case_id, question in cases
                        for mode in ('recent', 'laboratory-graph') for repeat in range(args.repeats)]
            random.Random(1729).shuffle(jobs)
            if args.only:
                selected = set(args.only.split(','))
                jobs = [job for job in jobs if job[0] in selected]
                if not jobs:
                    raise ValueError('No selected case IDs exist')
            def record_turn(case_id, question, mode, repeat, chat):
                """Measure one real turn, including async completion, and save it before continuing."""
                before = len(observed)
                started = time.perf_counter()
                status, result = call(origin + '/api/chat', {'chatId': chat, 'message': question})
                result = final_result(origin, status, result)
                answer = result.get('message', '')
                calls = observed[before:]
                row = {'case': case_id, 'mode': mode, 'repeat': repeat, 'status': status,
                       'answer': answer, 'complete': bool(answer) and not result.get('isTruncated', False),
                       'checksPassed': quality(case_id, answer), 'elapsedMs': round((time.perf_counter() - started) * 1000),
                       'modelCalls': len(calls), 'calls': calls, 'context': result.get('context'),
                       'subchats': [x.get('role') for x in result.get('subchats', [])]}
                rows.append(row)
                (artifacts / 'results.json').write_text(json.dumps(rows, ensure_ascii=False, indent=2))
                print(json.dumps({k: row[k] for k in ('case', 'mode', 'repeat', 'checksPassed', 'complete', 'modelCalls', 'elapsedMs')}, ensure_ascii=False), flush=True)
                return row

            for case_id, question, mode, repeat in jobs:
                chat = call(origin + '/api/chats', {'title': 'Synthetic ' + case_id})[1]['id']
                if args.graph_comparison:
                    call(origin + '/api/chats/' + chat + '/context-mode', {'mode': mode}, method='PUT')
                    seeds = [history_entry(chat, 'Vega: port=8401; enabled=true; label="null"; timeout=18.', 'Параметры получены.'),
                             history_entry(chat, 'Источник A: Orion port=7301. Приоритет источников не задан.', 'Источник A записан.')]
                    seeds.extend(history_entry(chat, f'Вопрос о маршруте автобуса, остановка {i}.', f'Обсудили остановку {i}.') for i in range(12))
                    seeds.append(history_entry(chat, 'Поправка для Vega: port=0; enabled=false. label и timeout без изменений.', 'Поправка получена.'))
                    seeds.append(history_entry(chat, 'Независимый источник B: Orion port=7302. Приоритет источников по-прежнему не задан.', 'Источник B записан.'))
                    seeds.extend(history_entry(chat, f'Теперь обсуждаем рецепты, блюдо {i}.', f'Рецепт {i} записан.') for i in range(8))
                    append_history(profile, seeds)
                if mode == 'unrelated':
                    append_history(profile, [history_entry(chat, f'Обсуждаем доставку посылки, этап {i}',
                        'STALE_DELIVERY_ONLY: отвечай только о доставке посылки.') for i in range(12)])
                elif mode == 'related':
                    append_history(profile, [history_entry(chat, 'Лимит: 5. Доступ: true.', 'Получены параметры.'),
                        history_entry(chat, 'Поправка: лимит теперь 0. Доступ не менялся.', 'Получена поправка.')])
                elif mode == 'stale_related':
                    append_history(profile, [history_entry(chat, 'Расскажи как Codex может создавать игры на unreal',
                        'Для ответа по коду нужны проект Atlas и имя метода или формулы для поиска.')])
                row = record_turn(case_id, question, mode, repeat, chat)
                if case_id == 'mwr' and row['checksPassed']:
                    record_turn('mwr_domain', 'В финансах. Ответь двумя короткими предложениями.', mode, repeat, chat)

        finally:
            if process is not None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
            relay.shutdown()
            relay.server_close()
    print('Saved', len(rows), 'real-model results to', artifacts, flush=True)
    if any(not row['checksPassed'] or not row['complete'] or row['modelCalls'] != 1 for row in rows):
        raise SystemExit(2)


if __name__ == '__main__':
    main()
