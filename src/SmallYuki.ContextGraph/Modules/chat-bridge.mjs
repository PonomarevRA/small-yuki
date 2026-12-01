import {createContextGraph, appendMessage, recordVisit} from 'context.mjs';
import {selectContext} from 'retrieval.mjs';
import {terms} from 'text.mjs';

/** Drops whole oldest exchanges and orphan concepts only; the host retains the original journal. */
function dropOldest(graph) {
  const oldest = Math.min(...graph.nodes.filter(n => n.kind === 'message').map(n => n.turn));
  const messages = graph.nodes.filter(n => n.kind === 'message' && n.turn !== oldest);
  const retained = new Set(messages.map(n => n.id));
  for (const edge of graph.edges) if (edge.type === 'mentions' && retained.has(edge.source)) retained.add(edge.target);
  return {...graph, nodes: graph.nodes.filter(n => retained.has(n.id)),
    edges: graph.edges.filter(e => retained.has(e.source) && retained.has(e.target)).map((e, i) => ({...e, id: `e:${i}:${e.type}`})),
    events: graph.events.filter(e => retained.has(e.nodeId))};
}

/** Appends one committed source per interpreter operation, retaining the module's capacity and interest semantics. */
export function appendChatMessage(snapshot, json) {
  const message = JSON.parse(json);
  let graph = snapshot ? JSON.parse(snapshot) : createContextGraph();
    // Capacity is measured by the original module, rather than guessed from message count.
    for (;;) {
      try {
        const priorConcepts = graph.nodes.filter(n => n.kind === 'concept');
        let next = appendMessage(graph, message);
        if (message.role === 'user') {
          const mentioned = new Set(terms(message.text).slice(0, 12));
          for (const concept of priorConcepts) {
            if (mentioned.has(concept.text)) next = recordVisit(next, {nodeId: concept.id, turn: message.turn});
          }
        }
        graph = next;
        break;
      } catch (error) {
        if (!String(error.message).includes('exceeds limit')) throw error;
        if (!graph.nodes.some(n => n.kind === 'message')) throw error;
        graph = dropOldest(graph);
      }
    }
  return JSON.stringify(graph);
}

/** Returns original lab ranking, including source IDs/components; neither retrieval nor drafts change weights. */
export function rankChatGraph(snapshot, options) {
  return JSON.stringify(selectContext(JSON.parse(snapshot), JSON.parse(options)));
}
