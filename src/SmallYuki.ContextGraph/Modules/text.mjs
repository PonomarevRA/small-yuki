const stop = new Set(['и','а','но','или','как','что','это','для','в','на','по','из','с','со','к','у','о','об','до','от','то','мы','вы','он','она','они','я','ты','ли','же','бы','быть','the','a','an','is','to','of','in','and','or','for','with','what','how']);
const aliases = new Map([
  ['кеш','cache'],['кэш','cache'],['кэша','cache'],['кеша','cache'],['cache','cache'],['кеширование','cache'],['кэширование','cache'],
  ['документация','docs'],['документации','docs'],['документ','docs'],['документы','docs'],['documentation','docs'],
  ['зависимости','dependency'],['зависимостей','dependency'],['dependencies','dependency'],['dependency','dependency'],
  ['временные','temporary'],['временная','temporary'],['временную','temporary'],['temporary','temporary'],
  ['карты','map'],['карту','map'],['карта','map'],['maps','map'],['map','map']
]);

/** Лексическая нормализация с малым явным RU/EN-словарём; это не embeddings и не NER. */
export function terms(text) {
  const raw = String(text).toLocaleLowerCase('ru').match(/[\p{L}\p{N}_-]+/gu) ?? [];
  const result = new Set();
  for (const word of raw) if (!stop.has(word) && word.length > 1) result.add(aliases.get(word) ?? word);
  return [...result];
}

/** Делит текст по предложениям, сохраняя отрицание; кандидаты не считаются установленными фактами. */
export function extractCandidates(text) {
  if (typeof text !== 'string' || text.length > 20000) throw new TypeError('Text must be a string up to 20000 characters');
  const sentences = text.split(/(?<=[.!?;\n])\s*/u);
  const candidates = [];
  for (const sentence of sentences) {
    const value = sentence.trim();
    if (value && terms(value).length) candidates.push({text: value, terms: terms(value)});
    if (candidates.length === 30) break;
  }
  return candidates;
}

/** Доля совпавших термов запроса; длинный документ не получает бонус за длину. */
export function lexicalRelevance(queryTerms, textTerms) {
  if (!queryTerms.length) return 0;
  const available = new Set(textTerms);
  let matches = 0;
  for (const term of queryTerms) if (available.has(term)) matches += 1;
  return matches / queryTerms.length;
}

/** Стабильный компактный хеш нужен только для идентичности терминов, не для безопасности. */
export function termId(term) {
  let hash = 2166136261;
  for (const char of term) hash = Math.imul(hash ^ char.codePointAt(0), 16777619) >>> 0;
  return `concept:${hash.toString(16)}`;
}
