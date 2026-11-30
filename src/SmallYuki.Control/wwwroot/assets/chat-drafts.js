(() => {
  'use strict';

  /**
   * Keeps at most twenty unsent drafts in this tab's memory. No draft is written to storage or sent by navigation.
   * @param {HTMLTextAreaElement} input The existing composer owned by the chat view.
   * @returns {object} Explicit selection, submitted-clear and deleted-chat operations.
   */
  function create(input) {
    const drafts = new Map();
    let currentKey = 'new:';

    /**

     * Save the current editor literally; never trim, truncate or parse the user's unfinished text.

     */
    function remember() {
      drafts.delete(currentKey);
      if (input.value) drafts.set(currentKey, input.value);
      while (drafts.size > 20) drafts.delete(drafts.keys().next().value);
    }

    /**

     * Switch only after saving the previous draft, including chats in another working project.

     */
    function select(key) {
      if (key === currentKey) return;
      remember(); currentKey = key; input.value = drafts.get(key) ?? '';
    }

    /**

     * A server-created chat adopts any text typed while its first response was in flight.

     */
    function bind(key) {
      drafts.delete(currentKey); currentKey = key; remember();
    }

    /**

     * Clear only the submitted draft; a later user edit remains protected by the caller's request revision.

     */
    function clear() { drafts.delete(currentKey); input.value = ''; }

    /**

     * Forget a deleted transcript's draft without restoring it under the next selected chat.

     */
    function remove(key) { drafts.delete(key); if (key === currentKey) clear(); }

    return { select, bind, clear, remove };
  }
  window.SmallYukiChatDrafts = { create };
})();
