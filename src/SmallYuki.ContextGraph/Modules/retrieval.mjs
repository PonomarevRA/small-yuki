import {clone, requireSnapshot, validTurn} from './schema.mjs';
import {terms, lexicalRelevance} from './text.mjs';

/** Актуальность на заданном ходе позволяет читать старые снимки без удаления истории исправлений. */
function isSuperseded(graph, node, turn) {
  const corrections = graph.edges.filter(e => e.type === 'supersedes' && e.target === node.id);
  if (!corrections.length) return node.lifecycle === 'superseded';
  return corrections.some(e => graph.nodes.find(n => n.id === e.source)?.turn <= turn);
}

/** Суммирует только допустимые прошлые сигналы; assistant/retrieval не образуют положительную петлю. */
function signals(graph, node, turn, halfLife) {
  const signalIds = new Set([node.id, ...(node.sourceIds ?? [])]);
  for (const edge of graph.edges) {
    if (edge.type === 'mentions' && signalIds.has(edge.source)) signalIds.add(edge.target);
  }
  let interestMass = 0;
  let rawVisits = 0;
  const attentionByKind = new Map();
  for (const event of graph.events) {
    if (!signalIds.has(event.nodeId) || event.turn > turn) continue;
    const decay = 2 ** (-(turn - event.turn) / halfLife);
    if (event.type === 'visit') {
      rawVisits += 1;
      if (event.kind === 'user_interest') interestMass += decay;
    }
    if (event.type === 'attention' && event.origin !== 'assistant') {
      const previous = attentionByKind.get(event.kind) ?? 0;
      attentionByKind.set(event.kind, Math.max(previous, event.weight * decay));
    }
  }
  let attentionMass = 0;
  for (const value of attentionByKind.values()) attentionMass += value;
  return {interest: 1 - Math.exp(-interestMass / 3), attention: Math.min(1, attentionMass), rawVisits};
}

/** Источники и epistemic status занимают тот же символьный бюджет, что и содержимое. */
function renderNode(node) {
  const origin = node.kind === 'claim' ? `${node.status}; sources:${node.sourceIds.join(',')}` : node.role;
  return `[${node.id}; ${origin}] ${node.text}`;
}

/** Отбирает claims либо, при отсутствии claims в scope, сообщения; бюджет измеряется в UTF-16 символах. */
export function selectContext(graph, options = {}) {
  requireSnapshot(graph);
  const {query = '', scope = 'default', budget = 1000, strategy = 'graph', halfLife = 8, version} = options;
  const turn = options.turn ?? Math.max(0, ...graph.nodes.map(n => n.turn));
  if (typeof query !== 'string' || query.length > 20000) throw new TypeError('Query must be a bounded string');
  if (typeof scope !== 'string' || !scope || scope.length > 100) throw new TypeError('Invalid scope');
  if (version !== undefined && (typeof version !== 'string' || version.length > 100)) throw new TypeError('Invalid version');
  if (!validTurn(turn) || !Number.isSafeInteger(budget) || budget < 0 || budget > 100000) throw new TypeError('Invalid turn or character budget');
  if (!['recency', 'frequency', 'graph'].includes(strategy) || !Number.isFinite(halfLife) || halfLife < 0.1 || halfLife > 100000) throw new TypeError('Invalid strategy or half-life');
  const queryTerms = terms(query);
  const excluded = [];
  const candidates = [];
  const hasClaims = graph.nodes.some(n => n.kind === 'claim' && n.scope === scope && n.turn <= turn);
  const relevanceById = new Map();
  for (const node of graph.nodes) {
    if (node.kind === 'concept' || (hasClaims && node.kind !== 'claim') || (!hasClaims && node.kind !== 'message')) continue;
    let reason;
    if (node.turn > turn) reason = 'future';
    else if (node.scope !== scope) reason = 'scope';
    else if (version !== undefined && node.version !== version) reason = 'version';
    else if (strategy === 'graph' && isSuperseded(graph, node, turn)) reason = 'superseded';
    if (reason) { excluded.push({id: node.id, reason}); continue; }
    const topicText = node.kind === 'claim' ? node.topics.join(' ') : '';
    const relevance = lexicalRelevance(queryTerms, terms(`${node.text} ${topicText}`));
    relevanceById.set(node.id, relevance);
    candidates.push({node, relevance});
  }
  const ranked = [];
  for (const {node, relevance} of candidates) {
    let bridge = 0;
    // Один явный шаг связи даёт доступ к связующему факту, но не заливает всю компоненту в контекст.
    for (const edge of graph.edges) {
      if (edge.type !== 'related_to') continue;
      const neighborId = edge.source === node.id ? edge.target : edge.target === node.id ? edge.source : null;
      if (neighborId) bridge = Math.max(bridge, (relevanceById.get(neighborId) ?? 0) * 0.5);
    }
    if (strategy === 'graph' && relevance === 0 && bridge === 0) { excluded.push({id: node.id, reason: 'irrelevant'}); continue; }
    const signal = signals(graph, node, turn, halfLife);
    const recency = 2 ** (-(turn - node.turn) / halfLife);
    const components = {relevance, recency, interest: signal.interest, attention: signal.attention, bridge, rawVisits: signal.rawVisits};
    let score;
    if (strategy === 'recency') score = node.turn;
    else if (strategy === 'frequency') score = signal.rawVisits;
    else score = 0.6 * relevance + 0.05 * recency + 0.15 * signal.interest + 0.35 * signal.attention + 0.2 * bridge;
    ranked.push({...clone(node), score, components});
  }
  ranked.sort((a, b) => b.score - a.score || b.turn - a.turn || a.id.localeCompare(b.id));
  const selected = [];
  const snippets = [];
  let usedBudget = 0;
  for (const node of ranked) {
    const snippet = renderNode(node);
    const cost = snippet.length + (selected.length ? 1 : 0);
    if (usedBudget + cost > budget) { excluded.push({id: node.id, reason: 'budget'}); continue; }
    selected.push({...node, rendered: snippet});
    snippets.push(snippet);
    usedBudget += cost;
  }
  return {selected, excluded, text: snippets.join('\n'), usedBudget, budget, strategy};
}

/** Документационная проекция перечисляет актуальные утверждения с provenance; не генерирует новые факты. */
export function projectDocumentation(graph, options = {}) {
  requireSnapshot(graph);
  const scope = options.scope ?? 'default';
  const turn = options.turn ?? Math.max(0, ...graph.nodes.map(n => n.turn));
  if (!validTurn(turn)) throw new TypeError('Invalid turn');
  if (typeof scope !== 'string' || !scope || scope.length > 100) throw new TypeError('Invalid scope');
  if (options.version !== undefined && (typeof options.version !== 'string' || options.version.length > 100)) throw new TypeError('Invalid version');
  const claims = [];
  for (const node of graph.nodes) {
    if (node.kind !== 'claim' || node.scope !== scope || node.turn > turn || node.status === 'disputed' || isSuperseded(graph, node, turn)) continue;
    if (options.version !== undefined && node.version !== options.version) continue;
    claims.push(clone(node));
  }
  claims.sort((a, b) => a.turn - b.turn || a.id.localeCompare(b.id));
  const lines = [`# Снимок утверждений: ${scope}`, '', 'Утверждения требуют проверки источников; asserted не означает verified.', ''];
  for (const claim of claims) lines.push(`- ${claim.text} [${claim.id}; ${claim.status}; ${claim.sourceIds.join(', ')}]`);
  return {text: lines.join('\n'), claims};
}
