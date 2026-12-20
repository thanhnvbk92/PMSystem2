import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createNdjsonParser, groupConversations, shouldShowBubble, tidyPartialMarkdown } from './chatUtils.js';

test('tidy_drops_unclosed_bold_marker', () => {
  assert.equal(tidyPartialMarkdown('Do đó, **qu'), 'Do đó, qu');
  assert.equal(tidyPartialMarkdown('**a** và **b'), '**a** và b');
});

test('tidy_keeps_balanced_markdown', () => {
  const s = '**Đậm** và `**không đậm**` xong';
  assert.equal(tidyPartialMarkdown(s), s);
  assert.equal(tidyPartialMarkdown(''), '');
  assert.equal(tidyPartialMarkdown(null), '');
});

test('tidy_ignores_bold_markers_inside_code', () => {
  assert.equal(tidyPartialMarkdown('x `a**b` **c'), 'x `a**b` c');
  assert.equal(tidyPartialMarkdown('```\na ** b\n```\n**c'), '```\na ** b\n```\nc');
});

test('tidy_closes_unclosed_code_fence', () => {
  assert.equal(tidyPartialMarkdown('Lệnh:\n```bash\nls **'), 'Lệnh:\n```bash\nls **\n```');
});

test('groups_by_day', () => {
  const now = new Date(2026, 11, 20, 10, 0);
  const list = [
    { id: 1, updatedAt: new Date(2026, 11, 20, 8, 0).toISOString() },
    { id: 2, updatedAt: new Date(2026, 11, 20, 0, 5).toISOString() },
    { id: 3, updatedAt: new Date(2026, 11, 15, 23, 0).toISOString() },
    { id: 4, updatedAt: new Date(2026, 11, 13, 0, 0).toISOString() },
    { id: 5, updatedAt: new Date(2026, 11, 12, 23, 59).toISOString() },
    { id: 6, updatedAt: new Date(2026, 11, 1, 9, 0).toISOString() },
  ];
  const groups = groupConversations(list, now);
  assert.deepEqual(groups.map(g => [g.label, g.items.map(i => i.id)]),
    [['Hôm nay', [1, 2]], ['7 ngày qua', [3, 4]], ['Cũ hơn', [5, 6]]]);
});

test('groups_skip_empty', () => {
  const now = new Date(2026, 11, 20, 10, 0);
  const groups = groupConversations([{ id: 1, updatedAt: new Date(2026, 10, 1).toISOString() }], now);
  assert.deepEqual(groups.map(g => g.label), ['Cũ hơn']);
  assert.deepEqual(groupConversations([], now), []);
});

test('ndjson_parser_handles_split_chunks', () => {
  const events = [];
  const p = createNdjsonParser(e => events.push(e));
  p.push('{"t":"Kiể');
  p.push('m"}\n{"t');
  p.push('":"tra"}\n\n');
  assert.deepEqual(events, [{ t: 'Kiểm' }, { t: 'tra' }]);
  p.push('{"done":true,"content":"x"}');
  assert.equal(events.length, 2);
  p.end();
  assert.deepEqual(events[2], { done: true, content: 'x' });
});

test('ndjson_parser_reports_bad_line', () => {
  const events = [];
  const p = createNdjsonParser(e => events.push(e));
  p.push('not json\n{"t":"a"}\n');
  assert.deepEqual(events, [{ error: 'Phản hồi không hợp lệ từ trợ lý' }, { t: 'a' }]);
});

test('bubble_visibility', () => {
  const user = { kind: 'person', isAdmin: false, permissions: { 'pmai/chat': 'view' } };
  assert.equal(shouldShowBubble(user, 'dashboard'), true);
  assert.equal(shouldShowBubble(user, 'pmai/chat'), false);
  assert.equal(shouldShowBubble({ ...user, kind: 'screen' }, 'dashboard'), false);
  assert.equal(shouldShowBubble({ ...user, permissions: {} }, 'dashboard'), false);
  assert.equal(shouldShowBubble({ kind: 'person', isAdmin: true, permissions: {} }, 'home'), true);
  assert.equal(shouldShowBubble(null, 'home'), false);
});
