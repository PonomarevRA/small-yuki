/** Ограничения лаборатории защищают импорт и сохраняют предсказуемый объём работы. */
export const LIMITS = Object.freeze({nodes: 500, edges: 2000, events: 5000, text: 20000, totalText: 500000});
const nodeKinds = new Set(['message', 'concept', 'claim']);
const edgeKinds = new Set(['responds_to', 'mentions', 'supports', 'supersedes', 'related_to']);
const attentionKinds = new Set(['explicit', 'open_question', 'conflict', 'constraint']);

/** Неизвестные поля не могут спрятать неограниченный payload вне измеряемых DTO. */
function checkKeys(value, allowed, errors, label) {
  for (const key of Object.keys(value)) if (!allowed.includes(key)) errors.push(`Unknown ${label} field: ${key}`);
}

/** Возвращает копию JSON DTO; не поддерживает функции, циклы и скрытые runtime-объекты. */
export function clone(value) {
  return JSON.parse(JSON.stringify(value));
}

/** Идентификаторы безопасны для Map и DOM-атрибутов; содержимое текста остаётся недоверенным. */
export function validId(value) {
  return typeof value === 'string' && /^[a-zA-Z0-9_.:-]{1,120}$/.test(value);
}

/** Номер хода — целое неотрицательное число, а не дата или номер токена. */
export function validTurn(value) {
  return Number.isSafeInteger(value) && value >= 0 && value <= 10000000;
}

/** Проверяет ограниченный JSON-снимок, включая ссылки, provenance и семантику событий. */
export function validateSnapshot(input) {
  const errors = [];
  if (!input || typeof input !== 'object' || Array.isArray(input)) return {valid: false, errors: ['Snapshot must be an object']};
  checkKeys(input, ['schemaVersion', 'kind', 'nodes', 'edges', 'events'], errors, 'snapshot');
  if (input.schemaVersion !== 1 || input.kind !== 'context') errors.push('Expected schemaVersion 1 and kind context');
  for (const key of ['nodes', 'edges', 'events']) {
    if (!Array.isArray(input[key])) errors.push(`${key} must be an array`);
    else if (input[key].length > LIMITS[key]) errors.push(`${key} exceeds limit ${LIMITS[key]}`);
  }
  if (errors.length) return {valid: false, errors};
  const nodes = new Map();
  let textSize = 0;
  for (const node of input.nodes) {
    if (!node || typeof node !== 'object') { errors.push('Invalid node'); continue; }
    const commonKeys = ['id','kind','text','turn','scope'];
    const kindKeys = node.kind === 'message' ? ['role'] : node.kind === 'claim' ? ['sourceIds','topics','status','lifecycle','version'] : [];
    checkKeys(node, [...commonKeys, ...kindKeys], errors, 'node');
    if (!validId(node.id) || nodes.has(node.id)) errors.push(`Invalid or duplicate node id: ${node.id}`);
    nodes.set(node.id, node);
    if (!nodeKinds.has(node.kind)) errors.push(`Invalid node kind: ${node.id}`);
    if (typeof node.text !== 'string' || node.text.length > LIMITS.text) errors.push(`Invalid node text: ${node.id}`);
    else textSize += node.text.length;
    if (typeof node.scope !== 'string' || !node.scope.length || node.scope.length > 100) errors.push(`Invalid scope: ${node.id}`);
    if (!validTurn(node.turn)) errors.push(`Invalid turn: ${node.id}`);
    if (node.kind === 'message' && !['user', 'assistant'].includes(node.role)) errors.push(`Invalid role: ${node.id}`);
    if (node.kind === 'claim') {
      if (!['asserted', 'verified', 'disputed'].includes(node.status)) errors.push(`Invalid epistemic status: ${node.id}`);
      if (!['active', 'superseded'].includes(node.lifecycle)) errors.push(`Invalid lifecycle: ${node.id}`);
      if (!Array.isArray(node.sourceIds) || !node.sourceIds.length || node.sourceIds.length > 100) errors.push(`Missing/bounded provenance: ${node.id}`);
      else if (node.sourceIds.some(id => !validId(id)) || new Set(node.sourceIds).size !== node.sourceIds.length) errors.push(`Invalid source IDs: ${node.id}`);
      if (!Array.isArray(node.topics) || node.topics.length > 30 || node.topics.some(t => typeof t !== 'string' || t.length > 100)) errors.push(`Invalid topics: ${node.id}`);
      if (node.version !== undefined && (typeof node.version !== 'string' || node.version.length > 100)) errors.push(`Invalid version: ${node.id}`);
    }
  }
  if (textSize > LIMITS.totalText) errors.push('Total node text exceeds limit');
  for (const node of input.nodes) {
    if (node?.kind !== 'claim' || !Array.isArray(node.sourceIds)) continue;
    for (const id of node.sourceIds) {
      const source = nodes.get(id);
      if (!source || source.kind !== 'message' || source.scope !== node.scope || source.turn > node.turn) errors.push(`Invalid claim source ${id} for ${node.id}`);
    }
  }
  const edgeIds = new Set();
  for (const edge of input.edges) {
    if (!edge || !validId(edge.id) || edgeIds.has(edge.id)) { errors.push('Invalid or duplicate edge id'); continue; }
    checkKeys(edge, ['id', 'source', 'target', 'type'], errors, 'edge');
    edgeIds.add(edge.id);
    const source = nodes.get(edge.source), target = nodes.get(edge.target);
    if (!source || !target || !edgeKinds.has(edge.type)) { errors.push(`Invalid edge ${edge.id}`); continue; }
    if (source.scope !== target.scope) errors.push(`Cross-scope edge ${edge.id}`);
    if (edge.type === 'supersedes' && (source.kind !== 'claim' || target.kind !== 'claim' || source.id === target.id || source.turn < target.turn || target.lifecycle !== 'superseded')) errors.push(`Invalid supersedes edge ${edge.id}`);
    if (edge.type === 'supports' && (source.kind !== 'message' || target.kind !== 'claim' || !Array.isArray(target.sourceIds) || !target.sourceIds.includes(source.id))) errors.push(`Invalid provenance edge ${edge.id}`);
    if (edge.type === 'responds_to' && (source.kind !== 'message' || target.kind !== 'message' || source.id === target.id || source.turn < target.turn)) errors.push(`Invalid reply edge ${edge.id}`);
    if (edge.type === 'mentions' && (source.kind !== 'message' || target.kind !== 'concept' || source.turn < target.turn)) errors.push(`Invalid mentions edge ${edge.id}`);
    if (edge.type === 'related_to' && (source.kind !== 'claim' || target.kind !== 'claim')) errors.push(`Invalid claim relation ${edge.id}`);
  }
  for (const event of input.events) {
    if (!event || !nodes.has(event.nodeId) || !validTurn(event.turn) || event.turn < nodes.get(event.nodeId).turn) { errors.push('Invalid event target/turn'); continue; }
    const allowed = event.type === 'attention' ? ['type','nodeId','turn','kind','weight','reason','origin'] : ['type','nodeId','turn','kind'];
    checkKeys(event, allowed, errors, 'event');
    if (event.type === 'visit') {
      if (!['user_interest', 'retrieval'].includes(event.kind)) errors.push('Invalid visit kind');
    } else if (event.type === 'attention') {
      if (!attentionKinds.has(event.kind) || !Number.isFinite(event.weight) || event.weight < 0 || event.weight > 1) errors.push('Invalid attention kind/weight');
      if (!['user', 'assistant', 'annotation'].includes(event.origin)) errors.push('Invalid attention origin');
      if (typeof event.reason !== 'string' || event.reason.length > 1000) errors.push('Invalid attention reason');
    } else errors.push('Invalid event type');
  }
  return {valid: errors.length === 0, errors};
}

/** Все публичные преобразования отклоняют некорректные DTO до работы со связями. */
export function requireSnapshot(graph) {
  const result = validateSnapshot(graph);
  if (!result.valid) throw new TypeError(result.errors.join('; '));
}
