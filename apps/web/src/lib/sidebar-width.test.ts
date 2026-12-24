import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  SIDEBAR_COLLAPSE_AT,
  SIDEBAR_DEFAULT_WIDTH,
  SIDEBAR_EXPAND_AT,
  SIDEBAR_FLICK_SPEED,
  SIDEBAR_ICON_WIDTH,
  SIDEBAR_MAX_WIDTH,
  SIDEBAR_MIN_WIDTH,
  clampSidebarWidth,
  dragSidebar,
  parseSidebarPreference,
  settleSidebar,
  sidebarLabelOpacity,
} from './sidebar-width';

test('拖动时宽度跟着指针走，过了分界线变成图标栏，拖回来又展开', () => {
  assert.deepEqual(dragSidebar(300, true), { open: true, width: 300 });
  assert.deepEqual(dragSidebar(SIDEBAR_COLLAPSE_AT, true), { open: true, width: SIDEBAR_COLLAPSE_AT });
  assert.deepEqual(dragSidebar(SIDEBAR_COLLAPSE_AT - 1, true), { open: false, width: SIDEBAR_ICON_WIDTH });
  assert.deepEqual(dragSidebar(SIDEBAR_EXPAND_AT - 1, false), { open: false, width: SIDEBAR_ICON_WIDTH });
  assert.deepEqual(dragSidebar(SIDEBAR_EXPAND_AT, false), { open: true, width: SIDEBAR_EXPAND_AT });
});

test('指针停在分界线附近抖动时，侧栏不来回跳', () => {
  let open = true;
  let changes = 0;
  for (const width of [SIDEBAR_COLLAPSE_AT, SIDEBAR_COLLAPSE_AT - 1, SIDEBAR_COLLAPSE_AT + 1, SIDEBAR_COLLAPSE_AT - 1, SIDEBAR_COLLAPSE_AT + 3]) {
    const next: boolean = dragSidebar(width, open).open;
    changes += next === open ? 0 : 1;
    open = next;
  }
  assert.equal(changes, 1);
});

test('拖过最大宽度后越拉越紧，不会一直变宽', () => {
  const near = dragSidebar(SIDEBAR_MAX_WIDTH + 10, true).width;
  const far = dragSidebar(SIDEBAR_MAX_WIDTH + 2000, true).width;
  assert.ok(near > SIDEBAR_MAX_WIDTH && near < SIDEBAR_MAX_WIDTH + 10);
  assert.ok(far > near && far < SIDEBAR_MAX_WIDTH + 20);
});

test('松手停在分界线右边就展开，宽度收进允许的范围', () => {
  assert.deepEqual(settleSidebar(SIDEBAR_COLLAPSE_AT + 5, 0, 280, true), { open: true, width: SIDEBAR_MIN_WIDTH });
  assert.deepEqual(settleSidebar(312.4, 0, 280, true), { open: true, width: 312 });
  assert.deepEqual(settleSidebar(900, 0, 280, true), { open: true, width: SIDEBAR_MAX_WIDTH });
});

test('收起时记住原来的宽度', () => {
  assert.deepEqual(settleSidebar(20, 0, 312, false), { open: false, width: 312 });
  assert.deepEqual(settleSidebar(SIDEBAR_COLLAPSE_AT + 5, 0, 312, false), { open: false, width: 312 });
});

test('甩得够快按方向决定，不用拖过分界线；慢慢拖不算', () => {
  const narrow = SIDEBAR_COLLAPSE_AT + 20;
  assert.equal(settleSidebar(narrow, -SIDEBAR_FLICK_SPEED, 280, true).open, false);
  assert.equal(settleSidebar(narrow, -SIDEBAR_FLICK_SPEED + 1, 280, true).open, true);
  assert.deepEqual(settleSidebar(SIDEBAR_COLLAPSE_AT - 20, SIDEBAR_FLICK_SPEED, 320, false), { open: true, width: 320 });
  assert.deepEqual(settleSidebar(SIDEBAR_MIN_WIDTH + 30, SIDEBAR_FLICK_SPEED, 320, true), { open: true, width: SIDEBAR_MIN_WIDTH + 30 });
  // 只是快速调宽窄，还没窄过最小宽度，不应该收起。
  assert.equal(settleSidebar(SIDEBAR_MIN_WIDTH + 40, -SIDEBAR_FLICK_SPEED * 3, 280, true).open, true);
});

test('文字随宽度变淡，到分界线时看不见', () => {
  assert.equal(sidebarLabelOpacity(SIDEBAR_DEFAULT_WIDTH), 1);
  assert.equal(sidebarLabelOpacity(SIDEBAR_MIN_WIDTH), 1);
  assert.equal(sidebarLabelOpacity(SIDEBAR_COLLAPSE_AT), 0);
  assert.equal(sidebarLabelOpacity(0), 0);
});

test('记住的状态读得回来，看不懂的内容用默认值', () => {
  assert.deepEqual(parseSidebarPreference(JSON.stringify({ open: false, width: 320 })), { open: false, width: 320 });
  assert.deepEqual(parseSidebarPreference(JSON.stringify({ open: true, width: 5000 })), { open: true, width: SIDEBAR_MAX_WIDTH });
  const fallback = { open: true, width: SIDEBAR_DEFAULT_WIDTH };
  for (const raw of [null, '', 'true', 'null', '{', '{"open":"no","width":"wide"}']) {
    assert.deepEqual(parseSidebarPreference(raw), fallback);
  }
  assert.equal(clampSidebarWidth(1), SIDEBAR_MIN_WIDTH);
});
