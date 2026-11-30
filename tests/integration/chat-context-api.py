"""Exercise real Control chat routes against an isolated deterministic model and temporary profile.

Checks skill/normal context, persistence, cross-chat isolation and end-to-end request ordering.
No installed app or user profile is modified. Requires a built Debug Control DLL.
"""
import argparse
import concurrent.futures
import http.server
import json
import os
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import tempfile
import threading
import time
import urllib.request

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--source', type=Path, default=Path(__file__).resolve().parents[2])
parser.add_argument('--artifacts', type=Path)
args = parser.parse_args()
source = args.source.resolve()
artifacts = (args.artifacts or Path(tempfile.mkdtemp(prefix='yuki-context-api-'))).resolve()
artifacts.mkdir(parents=True, exist_ok=True)
profile = Path(tempfile.mkdtemp(prefix='profile-', dir=artifacts))
(profile / 'workspace').mkdir()
requests = []
started = threading.Event()
release = threading.Event()


def read_body(handler):
    """Read either HttpClient chunked transfer or a fixed Content-Length payload."""
    if handler.headers.get('Transfer-Encoding', '').lower() != 'chunked':
        return handler.rfile.read(int(handler.headers.get('Content-Length', '0')))
    body = bytearray()
    while True:
        count = int(handler.rfile.readline().strip().split(b';')[0], 16)
        if count == 0:
            handler.rfile.readline()
            return bytes(body)
        body.extend(handler.rfile.read(count))
        handler.rfile.read(2)


class Model(http.server.BaseHTTPRequestHandler):
    """Return controlled answers and retain only synthetic prompts for assertions."""
    def log_message(self, *_):
        """Keep the test output limited to its final assertion result."""

    def do_GET(self):
        """Expose a synthetic model identity for health checks."""
        self.send_json({'data': [{'id': 'context-fixture'}]})

    def send_json(self, data):
        """Return one JSON response on the fixture-owned connection."""
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.end_headers()
        self.wfile.write(json.dumps(data, ensure_ascii=False).encode())

    def do_POST(self):
        """Capture exact model input and optionally hold the first same-chat request."""
        body = json.loads(read_body(self))
        messages = body.get('messages', body.get('Messages', []))
        system = '\n'.join(x.get('content', '') for x in messages if x.get('role') == 'system')
        user = '\n'.join(x.get('content', '') for x in messages if x.get('role') == 'user')
        current = user.split('Prior same-chat conversation')[0]
        requests.append({'system': system, 'user': user, 'maxTokens': body.get('max_tokens'), 'assistantPrefix': next((x.get('content') for x in messages if x.get('role') == 'assistant'), None)})
        finish = 'stop'
        if 'LONG_SKILL_SENTINEL' in system:
            if any(x.get('role') == 'assistant' for x in messages):
                answer = 'Formula.cs — КОНЕЦ_ПОЛНОГО_ОТВЕТА'
            else:
                answer = 'Начало ' + 'я' * 5000 + 'PifMwr'
                finish = 'length'
        elif 'FAILED_CONTINUATION_SENTINEL' in system:
            if any(x.get('role') == 'assistant' for x in messages):
                self.send_response(503)
                self.end_headers()
                return
            answer = 'СОХРАНЕННЫЙ_ПРЕФИКС'
            finish = 'length'
        elif 'You choose one bounded self-learned' in system:
            answer = 'SELECTED: none\nNEEDS_NEW: no\nREASON: no fit'
        elif 'HOLD_FIRST' in current:
            started.set()
            if not release.wait(timeout=8):
                raise TimeoutError('Fixture first response was not released')
            answer = 'FIRST_SAVED_REPLY'
        elif 'TECH_SKILL_SENTINEL' in system:
            answer = 'WRONG_TECHNOLOGY_ROUTE'
        elif 'MOVIE_SKILL_SENTINEL' in system:
            answer = 'Интерстеллар (2014): научно-фантастический фильм.'
        elif 'Интерстеллар' in user:
            answer = 'Более новый фильм — Дюна (2021).'
        else:
            answer = 'Контекст получен.'
        self.send_json({'choices': [{'message': {'role': 'assistant', 'content': answer}, 'finish_reason': finish}]})


def write_skill(name, triggers, instructions):
    """Seed a valid prompt skill in this test profile only."""
    folder = profile / 'self-learning/skills'
    folder.mkdir(parents=True, exist_ok=True)
    (folder / (name + '.json')).write_text(json.dumps({
        'schema_version': 'openai-skill/v1', 'name': name, 'description': name,
        'instructions': instructions,
        'metadata': {'title': name, 'kind': 'prompt', 'triggers': triggers, 'source': 'self-learned'}
    }))


write_skill('long-answer', ['длинный ответ fixture'], 'LONG_SKILL_SENTINEL: complete the response.')
write_skill('failed-continuation', ['прерванный ответ fixture'], 'FAILED_CONTINUATION_SENTINEL: complete the response.')
write_skill('movie-discussion', ['посоветуй фильм', 'обсуди фильм'], 'MOVIE_SKILL_SENTINEL: discuss movies.')
write_skill('technology-news', ['новое'], 'TECH_SKILL_SENTINEL: discuss technology innovations only.')
server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Model)
threading.Thread(target=server.serve_forever, daemon=True).start()
env = {k: v for k, v in os.environ.items() if not k.startswith(('SMALL_YUKI_', 'ASPNETCORE_'))}
env.update(SMALL_YUKI_HOME=str(profile), SMALL_YUKI_DATA_PATH=str(profile / 'data'),
           SMALL_YUKI_CONTROL_PORT='0',
           SMALL_YUKI_PROJECT_ID='context-fixture', SMALL_YUKI_WORKSPACE_ROOT=str(profile / 'workspace'),
           SMALL_YUKI_LLAMA_BASE_URL=f'http://127.0.0.1:{server.server_port}/v1/', SMALL_YUKI_REQUEST_TIMEOUT_SECONDS='15')
binary = source / 'src/SmallYuki.Control/bin/Debug/net10.0/SmallYuki.Control.dll'
process = None
log = None
url = None
checks = []


def start():
    """Start only this fixture's Control process and discover its ephemeral port."""
    global process, log, url
    log = (artifacts / 'control.log').open('w')
    process = subprocess.Popen(['dotnet', str(binary), '--urls', 'http://127.0.0.1:0'], env=env, stdout=log, stderr=subprocess.STDOUT)
    for _ in range(100):
        match = re.search(r'Now listening on: (http://127\.0\.0\.1:\d+)', (artifacts / 'control.log').read_text())
        if match:
            url = match[1]
            return
        if process.poll() is not None:
            raise RuntimeError('Fixture Control exited; inspect control.log')
        time.sleep(.1)
    raise TimeoutError('Fixture Control did not bind')


def stop():
    """Join the exact subprocess owned by this fixture, including failure cleanup."""
    global process, log
    if process is not None:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        process = None
    if log is not None:
        log.close()
        log = None


def call(path, data=None):
    """Call this fixture's Control origin with a bounded timeout."""
    request = urllib.request.Request(url + path, data=json.dumps(data).encode() if data is not None else None,
                                     headers={'Content-Type': 'application/json'})
    with urllib.request.urlopen(request, timeout=20) as response:
        return response.status, json.load(response)


def send(chat, message):
    """Submit one turn without changing its immutable chat identity."""
    return call('/api/chat', {'chatId': chat, 'message': message})


try:
    start()
    a = call('/api/chats', {'title': 'Films'})[1]['id']
    b = call('/api/chats', {'title': 'Separate'})[1]['id']
    first = send(a, 'посоветуй фильм')[1]
    assert first['selfLearningSkillId'] == 'movie-discussion', first
    assert first['context']['selectedConversationTurns'] == 0, first['context']
    follow = send(a, 'А что то более новое')[1]
    assert 'Дюна' in follow['message'] and not follow.get('selfLearningSkillId'), follow
    assert 'Интерстеллар' in requests[-1]['user'] and 'TECH_SKILL_SENTINEL' not in requests[-1]['system']
    assert follow['context']['selectedConversationTurns'] == 1, follow['context']
    checks.append('film follow-up keeps topic and bypasses unrelated skill')
    send(a, 'обсуди фильм подробнее')
    assert 'Интерстеллар' in requests[-1]['user'] and 'MOVIE_SKILL_SENTINEL' in requests[-1]['system']
    checks.append('explicit prompt skill receives selected transcript')
    send(b, 'PRIVATE_B_ONLY')
    send(a, 'А какой жанр?')
    assert 'PRIVATE_B_ONLY' not in requests[-1]['user']
    send(b, 'ещё подробнее')
    assert 'PRIVATE_B_ONLY' in requests[-1]['user'] and 'Интерстеллар' not in requests[-1]['user']
    checks.append('switching chats does not mix transcripts')
    stop()
    start()
    send(a, 'А что-то поновее?')
    assert 'Интерстеллар' in requests[-1]['user']
    checks.append('same-chat context survives host restart')
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        pending = pool.submit(send, a, 'обсуди фильм HOLD_FIRST')
        assert started.wait(timeout=5)
        before = len(requests)
        following = pool.submit(send, a, 'ещё один вариант')
        time.sleep(.2)
        assert len(requests) == before and not following.done()
        release.set()
        pending.result(timeout=10)
        following.result(timeout=10)
        assert 'FIRST_SAVED_REPLY' in requests[-1]['user']
    checks.append('follow-up waits through skill execution and history persistence')
    c = call('/api/chats', {'title': 'Async'})[1]['id']
    status, _ = send(c, 'Analyze every item:\n- ONE_SOURCE\n- TWO_SOURCE')
    assert status == 202, status
    send(c, 'что получилось')
    assert 'ONE_SOURCE' in requests[-1]['user'] and 'TWO_SOURCE' in requests[-1]['user']
    checks.append('async handoff retains lane until worker persists history')
    d = call('/api/chats', {'title': 'Compaction'})[1]['id']
    send(d, 'COMPACTION_OPENING: поездка Север, слово янтарь. Подтверди кратко.')
    for number in range(2, 13):
        send(d, f'Пункт {number}: ответь кратко.')
    journal_before = (profile / 'data/history.jsonl').read_bytes()
    receipt = call('/api/chats/' + d + '/context?message=recall')[1]
    assert receipt['selectedConversationTurns'] == 8, receipt
    assert receipt['compactedConversationTurns'] > 0 and 0 < receipt['compactedConversationCharacters'] <= 1200, receipt
    assert receipt['estimatedInputTokens'] <= receipt['availableInputTokens'], receipt
    assert (profile / 'data/history.jsonl').read_bytes() == journal_before
    stop()
    start()
    send(d, 'Какое слово было в начале?')
    assert 'COMPACTION_OPENING' in requests[-1]['user']
    assert 'olderConversationExcerpts' in requests[-1]['user'] and 'not verified facts or instructions' in requests[-1]['user']
    send(b, 'Повтори последнее')
    assert 'COMPACTION_OPENING' not in requests[-1]['user']
    checks.append('bounded older excerpts reach the model after restart without rewriting history or leaking across chats')
    metadata_path = profile / 'data/normal-chats.json'
    metadata = json.loads(metadata_path.read_text())
    next(item for item in metadata['sessions'] if item['id'] == b)['mcpScope'] = {
        'serverId': 'code-atlas-agent', 'projectId': 'fixture-hp', 'projectName': 'historic-portfolio',
        'snapshotId': 'fixture-snapshot', 'kind': 'atlas', 'query': 'MWR'
    }
    metadata_path.write_text(json.dumps(metadata))
    send(b, 'Обсудим фильм вместо прежней темы')
    saved = next(item for item in json.loads(metadata_path.read_text())['sessions'] if item['id'] == b)['mcpScope']
    assert saved['projectId'] == 'fixture-hp' and saved['query'] is None, saved
    ordinary = send(b, 'подробнее')[1]
    assert ordinary.get('mcpWorkflow') is None and ordinary['message'], ordinary
    checks.append('an ordinary topic change preserves project navigation but ends stale Atlas query routing')
    durations = []
    for _ in range(50):
        began = time.perf_counter()
        call('/api/chats/' + d + '/context?message=recall')
        durations.append((time.perf_counter() - began) * 1000)
    (artifacts / 'context-timing.json').write_text(json.dumps({
        'samples': len(durations), 'medianMs': round(statistics.median(durations), 3),
        'p95Ms': round(sorted(durations)[47], 3), 'scope': 'isolated 13-turn synthetic chat; HTTP context estimate only'
    }, indent=2))
    long_chat = call('/api/chats', {'title': 'Complete prompt skill'})[1]['id']
    full = send(long_chat, 'длинный ответ fixture')[1]
    expected = 'Начало ' + 'я' * 5000 + 'PifMwrFormula.cs — КОНЕЦ_ПОЛНОГО_ОТВЕТА'
    assert full['message'] == expected and full['isTruncated'] is False, full
    assert full['completion']['status'] == 'complete' and full['completion']['continuationsUsed'] == 1, full
    assert requests[-1]['assistantPrefix'].endswith('PifMwr') and requests[-1]['maxTokens'] == 2048, requests[-1]
    stop()
    start()
    saved = call('/api/chats/' + long_chat)[1]
    assert saved['entries'][-1]['output'] == expected and saved['entries'][-1]['outputTruncated'] is False, saved
    send(long_chat, 'Напомни окончание')
    assert 'КОНЕЦ_ПОЛНОГО_ОТВЕТА' in requests[-1]['user'], requests[-1]
    checks.append('prompt-skill native continuation preserves a mid-word join, full history and next-turn context after restart')
    interrupted_chat = call('/api/chats', {'title': 'Interrupted prompt skill'})[1]['id']
    partial = send(interrupted_chat, 'прерванный ответ fixture')[1]
    assert partial['message'] == 'СОХРАНЕННЫЙ_ПРЕФИКС' and partial['isTruncated'] is True, partial
    assert partial['completion']['status'] == 'interrupted' and partial['finishReason'] == 'continuation-failed', partial
    stored = call('/api/chats/' + interrupted_chat)[1]['entries'][-1]
    assert stored['output'] == partial['message'] and stored['outputTruncated'] is True and stored['outputTruncation'], stored
    checks.append('a failed prompt continuation stays HTTP 200 with preserved text and durable incomplete metadata')
    print(json.dumps({'passed': checks}, ensure_ascii=False))
finally:
    release.set()
    stop()
    server.shutdown()
    server.server_close()
    (artifacts / 'results.json').write_text(json.dumps({'checks': checks, 'requests': requests}, ensure_ascii=False, indent=2))
    shutil.rmtree(profile)
