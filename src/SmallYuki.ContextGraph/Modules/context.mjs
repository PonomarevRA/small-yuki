import {clone, requireSnapshot, validId} from './schema.mjs';
import {terms, termId} from './text.mjs';

/** Пустой JSON-совместимый граф; состояние и персистентность принадлежат вызывающему приложению. */
export function createContextGraph() {
  return {schemaVersion: 1, kind: 'context', nodes: [], edges: [], events: []};
}

/** Добавляет уникальную связь; её идентичность не зависит от порядка отображения. */
function edge(graph, source, target, type) {
  const id = `e:${graph.edges.length}:${type}`;
  if (!graph.edges.some(e => e.source === source && e.target === target && e.type === type)) graph.edges.push({id, source, target, type});
}

/** Сообщения неизменяемы; термы являются только лексическими концептами, не извлечёнными сущностями. */
export function appendMessage(graph, message) {
  requireSnapshot(graph);
  const next = clone(graph);
  const {id, role, text, turn, scope = 'default'} = message ?? {};
  if (!validId(id) || next.nodes.some(n => n.id === id)) throw new TypeError('Message id must be unique and valid');
  const node = {id, kind: 'message', role, text, turn, scope};
  next.nodes.push(node);
  requireSnapshot(next);
  const previous = [...graph.nodes].reverse().find(n => n.kind === 'message' && n.scope === scope && n.turn <= turn);
  if (previous) edge(next, id, previous.id, 'responds_to');
  const extracted = terms(text).slice(0, 12);
  for (const term of extracted) {
    // Scope входит в concept identity: одинаковое имя проекта не объединяет два пространства.
    const conceptId = `${termId(scope)}:${termId(term)}`;
    const existing = next.nodes.find(n => n.id === conceptId);
    if (!existing) next.nodes.push({id: conceptId, kind: 'concept', text: term, scope, turn});
    edge(next, id, conceptId, 'mentions');
  }
  requireSnapshot(next);
  return next;
}

/** Добавляет аннотированное/модельное утверждение с явным источником; не повышает его истинность. */
export function addClaim(graph, claim) {
  requireSnapshot(graph);
  const next = clone(graph);
  const {id, text, turn, scope = 'default', sourceIds, topics = [], status = 'asserted', version, supersedes, links = []} = claim ?? {};
  if (!validId(id) || next.nodes.some(n => n.id === id)) throw new TypeError('Claim id must be unique and valid');
  if (!Array.isArray(sourceIds)) throw new TypeError('sourceIds must be a nonempty list of existing message IDs');
  if (!Array.isArray(links) || links.length > 100) throw new TypeError('links must be a bounded list');
  const node = {id, kind: 'claim', text, turn, scope, sourceIds: clone(sourceIds), topics: clone(topics), status, lifecycle: 'active'};
  if (version !== undefined) node.version = version;
  next.nodes.push(node);
  if (supersedes !== undefined) {
    const old = next.nodes.find(n => n.id === supersedes);
    if (!old || old.kind !== 'claim' || old.scope !== scope || old.turn > turn || old.id === id) throw new TypeError('supersedes must reference an earlier same-scope claim');
    old.lifecycle = 'superseded';
    edge(next, id, old.id, 'supersedes');
  }
  requireSnapshot(next);
  for (const sourceId of sourceIds) edge(next, sourceId, id, 'supports');
  for (const targetId of links) {
    const target = next.nodes.find(n => n.id === targetId);
    if (!target || target.kind !== 'claim' || target.scope !== scope) throw new TypeError('links must reference existing same-scope claims');
    edge(next, id, targetId, 'related_to');
  }
  requireSnapshot(next);
  return next;
}

/** Явное посещение — отдельное событие; retrieval никогда автоматически не означает интерес. */
export function recordVisit(graph, {nodeId, turn, kind = 'user_interest'}) {
  requireSnapshot(graph);
  const next = clone(graph);
  next.events.push({type: 'visit', nodeId, turn, kind});
  requireSnapshot(next);
  return next;
}

/** Приоритетный сигнал хранит происхождение и причину; историческое имя API не означает текстовую опору. */
export function markAttention(graph, {nodeId, kind = 'explicit', weight = 1, turn, reason = '', origin = 'user'}) {
  requireSnapshot(graph);
  const next = clone(graph);
  next.events.push({type: 'attention', nodeId, kind, weight, turn, reason, origin});
  requireSnapshot(next);
  return next;
}
