/**
 * Which way a key steps through a list: J and K everywhere, and the arrow keys in the list, but not while they mean
 * something else, or would lose a message that hasn't been sent yet.
 */
export function readStep(event: KeyboardEvent, list: Element): 'older' | 'newer' | undefined {
  const target = event.target as Element;
  const isTyping = target.closest?.('input, select, textarea') != null;
  const hasUnsent = document.querySelector('.unsent') !== null;
  const hasModifier = event.ctrlKey || event.metaKey || event.altKey;
  const isInList = list.contains(target);
  const key = event.key.toLowerCase();
  const isOlder = key === 'j' || (isInList && key === 'arrowdown');
  const isNewer = key === 'k' || (isInList && key === 'arrowup');
  const step = isOlder ? 'older' : isNewer ? 'newer' : undefined;
  return isTyping || hasUnsent || hasModifier ? undefined : step;
}
