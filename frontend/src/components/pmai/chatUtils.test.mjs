import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createIdGuard, createNdjsonParser, fitSize, groupConversations, isMissingConversation, MAX_IMAGES, pickImages, shouldShowBubble, tidyPartialMarkdown } from './chatUtils.js';

test('fit_size_keeps_ratio_and_small_images', () => {
  assert.deepEqual(fitSize(4000, 3000), { width: 1600, height: 1200 });
  assert.deepEqual(fitSize(1080, 2400), { width: 720, height: 1600 });
  assert.deepEqual(fitSize(800, 600), { width: 800, height: 600 });
  assert.deepEqual(fitSize(3000, 1000, 1000), { width: 1000, height: 333 });
});

test('pick_images_limits_and_errors', () => {
  const img = (name, size = 1000, type = 'image/png') => ({ name, size, type });
  assert.equal(MAX_IMAGES, 3);
  let r = pickImages(0, [img('a'), img('b')]);
  assert.equal(r.accepted.length, 2); assert.equal(r.error, null);
  r = pickImages(2, [img('a'), img('b')]);
  assert.deepEqual(r.accepted.map(f => f.name), ['a']); assert.equal(r.error, 'Tối đa 3 ảnh mỗi câu');
  r = pickImages(0, [img('a'), { name: 'x.pdf', size: 10, type: 'application/pdf' }]);
  assert.deepEqual(r.accepted.map(f => f.name), ['a']); assert.equal(r.error, 'Chỉ gửi được ảnh');
  r = pickImages(0, [img('big', 21 * 1024 * 1024)]);
  assert.equal(r.accepted.length, 0); assert.equal(r.error, 'Ảnh quá lớn (tối đa 20MB)');
  r = pickImages(3, [img('a')]);
  assert.equal(r.accepted.length, 0); assert.equal(r.error, 'Tối đa 3 ảnh mỗi câu');
});

test('missing_conversation_detected_from_axios_and_stream_errors', () => {
  assert.equal(isMissingConversation({ response: { status: 404, data: { code: 'not_found' } } }), true);
  assert.equal(isMissingConversation(Object.assign(new Error('x'), { status: 404, code: 'not_found' })), true);
  assert.equal(isMissingConversation({ response: { status: 403, data: { code: 'forbidden' } } }), false);
  assert.equal(isMissingConversation(new TypeError('Failed to fetch')), false);
  assert.equal(isMissingConversation(null), false);
});

test('id_guard_ignores_results_for_a_conversation_left_mid_answer', () => {
  const g = createIdGuard(1);
  const shown = [];
  const show = (id, msgs) => g.ifCurrent(id, () => shown.push(msgs));
  show(1, 'A1');
  g.set(2);              // người dùng bấm sang cuộc B khi A đang trả lời
  show(2, 'B');          // B tải xong
  show(1, 'A-reload');   // câu trả lời của A kết thúc muộn, tải lại A
  assert.deepEqual(shown, ['A1', 'B']);
  assert.equal(g.isCurrent(1), false);
  assert.equal(g.isCurrent(2), true);
});

test('id_guard_accepts_newly_created_conversation_before_props_update', () => {
  const g = createIdGuard(null);
  g.set(7);              // gửi tin đầu: cuộc 7 vừa tạo, props chưa kịp đổi
  let got = null;
  g.ifCurrent(7, () => { got = 'ok'; });
  assert.equal(got, 'ok');
});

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
