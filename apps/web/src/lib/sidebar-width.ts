/**
 * 侧栏宽度的规则：能拖多宽、拖到多窄会收成图标栏、松手后停在哪里。
 * 只有计算，不碰界面，单独测试；界面部分在 components/app/sidebar-resizer.tsx。
 */
export const SIDEBAR_ICON_WIDTH = 48;
export const SIDEBAR_MIN_WIDTH = 200;
export const SIDEBAR_DEFAULT_WIDTH = 256;
export const SIDEBAR_MAX_WIDTH = 400;

/** 键盘每按一下左右键改变的宽度。 */
export const SIDEBAR_KEYBOARD_STEP = 16;

/** 收起和展开的分界线：图标栏和最小宽度的正中间。 */
export const SIDEBAR_COLLAPSE_AT = (SIDEBAR_ICON_WIDTH + SIDEBAR_MIN_WIDTH) / 2;

/** 松手前的速度（像素每秒）超过它算「甩」，不用拖过分界线也收起或展开。 */
export const SIDEBAR_FLICK_SPEED = 500;

/** 拖过最大宽度以后还能被拉出去多少，松手弹回，让人感到到头了。 */
const MAX_OVERSHOOT = 20;

export function clampSidebarWidth(width: number) {
  return Math.round(Math.min(SIDEBAR_MAX_WIDTH, Math.max(SIDEBAR_MIN_WIDTH, width)));
}

/** 拖动中的显示：过了分界线是图标栏，否则宽度跟着指针走，超出最大宽度后越拉越紧。 */
export function dragSidebar(pointerWidth: number): { open: boolean; width: number } {
  if (pointerWidth < SIDEBAR_COLLAPSE_AT) {
    return { open: false, width: SIDEBAR_ICON_WIDTH };
  }

  const beyond = pointerWidth - SIDEBAR_MAX_WIDTH;
  return { open: true, width: beyond <= 0 ? pointerWidth : SIDEBAR_MAX_WIDTH + (beyond * MAX_OVERSHOOT) / (beyond + MAX_OVERSHOOT * 2) };
}

/**
 * 松手后的结果。甩得够快按方向决定，否则看停在分界线的哪一边。
 * 收起时保留原来的宽度，下次展开还是那么宽。
 */
export function settleSidebar(pointerWidth: number, speed: number, previousWidth: number): { open: boolean; width: number } {
  const flungShut = speed <= -SIDEBAR_FLICK_SPEED && pointerWidth < SIDEBAR_MIN_WIDTH;
  const flungOpen = speed >= SIDEBAR_FLICK_SPEED && pointerWidth > SIDEBAR_ICON_WIDTH;
  const open = flungOpen || (!flungShut && dragSidebar(pointerWidth).open);
  return open ? { open, width: clampSidebarWidth(pointerWidth) } : { open, width: previousWidth };
}

/** 文字的不透明度：窄过最小宽度后随宽度变淡，到分界线时正好看不见，收成图标栏时不会突然消失。 */
export function sidebarLabelOpacity(width: number) {
  const progress = (width - SIDEBAR_COLLAPSE_AT) / (SIDEBAR_MIN_WIDTH - SIDEBAR_COLLAPSE_AT);
  return Math.min(1, Math.max(0, progress));
}

/** 本机记住的侧栏状态。内容不认识（旧格式、被改坏）时返回默认值。 */
export function parseSidebarPreference(raw: string | null): { open: boolean; width: number } {
  const fallback = { open: true, width: SIDEBAR_DEFAULT_WIDTH };
  if (!raw) {
    return fallback;
  }

  try {
    const value: unknown = JSON.parse(raw);
    if (typeof value !== 'object' || value === null) {
      return fallback;
    }

    const { open, width } = value as { open?: unknown; width?: unknown };
    return {
      open: typeof open === 'boolean' ? open : fallback.open,
      width: typeof width === 'number' && Number.isFinite(width) ? clampSidebarWidth(width) : fallback.width,
    };
  } catch {
    return fallback;
  }
}
