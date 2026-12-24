'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { useSidebar } from '@/components/ui/sidebar';
import {
  SIDEBAR_ICON_WIDTH,
  SIDEBAR_KEYBOARD_STEP,
  SIDEBAR_MAX_WIDTH,
  SIDEBAR_MIN_WIDTH,
  clampSidebarWidth,
  dragSidebar,
  parseSidebarPreference,
  settleSidebar,
  sidebarLabelOpacity,
} from '@/lib/sidebar-width';

const STORAGE_KEY = 'ainative.sidebar';

/** 收起、展开的过渡时长，和 ui/sidebar.tsx 里的一致。 */
const SNAP_MS = 220;

/** 指针移动不到这么多像素算点击，不算拖动。 */
const CLICK_SLOP = 4;

/** 侧栏的宽窄和收起状态，记在这台设备的浏览器里。只在登录后的工作台里使用，那时已经在浏览器中运行。 */
export function useSidebarPreference() {
  const [preference, setPreference] = useState(() => {
    try {
      return parseSidebarPreference(window.localStorage.getItem(STORAGE_KEY));
    } catch {
      return parseSidebarPreference(null);
    }
  });
  const update = useCallback((change: Partial<{ open: boolean; width: number }>) => {
    setPreference((current) => {
      const next = { ...current, ...change };
      try {
        window.localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
      } catch {
        // 浏览器禁用了本地存储：这次照常生效，只是下次打开不记得。
      }

      return next;
    });
  }, []);

  return [preference, update] as const;
}

/**
 * 侧栏右边缘的把手：拖动改宽窄，拖过分界线收成图标栏，拖回来展开；点一下切换收起和展开。
 * 键盘：左右键调宽窄（到最窄再按一次收起），Home / End 到最窄 / 最宽，回车切换。
 *
 * 拖动时直接改外层的 CSS 变量，不经过 React，页面内容再多也跟得上指针；松手才写进状态。
 */
export function SidebarResizer({ width, onWidthChange }: { width: number; onWidthChange: (width: number) => void }) {
  const { open, setOpen, isMobile } = useSidebar();
  const handle = useRef<HTMLDivElement>(null);
  const stopDrag = useRef<(() => void) | null>(null);

  useEffect(() => () => stopDrag.current?.(), []);

  if (isMobile) {
    return null;
  }

  const wrapper = () => handle.current?.closest<HTMLElement>('[data-slot=sidebar-wrapper]') ?? null;

  const paint = (next: number) => {
    const element = wrapper();
    element?.style.setProperty('--sidebar-width', `${next}px`);
    element?.style.setProperty('--sidebar-label-opacity', String(sidebarLabelOpacity(next)));
  };

  const commit = (next: { open: boolean; width: number }) => {
    paint(next.width);
    onWidthChange(next.width);
    setOpen(next.open);
  };

  const startDrag = (event: React.PointerEvent<HTMLDivElement>) => {
    // Mac 上按住 Control 点击是右键菜单，不算拖动。
    if (event.button !== 0 || !event.isPrimary || event.ctrlKey) {
      return;
    }

    event.preventDefault();
    stopDrag.current?.();
    const element = wrapper();
    const target = event.currentTarget;
    const { pointerId } = event;
    const startX = event.clientX;
    const startWidth = open ? width : SIDEBAR_ICON_WIDTH;
    let samples = [{ x: startX, at: event.timeStamp }];
    let moved = false;
    let shownOpen = open;
    let snapping: ReturnType<typeof setTimeout> | undefined;
    target.setPointerCapture(pointerId);

    const follow = () => {
      if (element) {
        element.dataset.resizing = 'true';
      }
    };

    const onMove = (e: PointerEvent) => {
      if (e.pointerId !== pointerId) {
        return;
      }

      // 在窗口外或右键菜单里松了手，松手事件没有送到：不再跟着指针走。
      if (e.buttons === 0) {
        onCancel();
        return;
      }

      if (!moved) {
        if (Math.abs(e.clientX - startX) < CLICK_SLOP) {
          return;
        }

        moved = true;
        document.documentElement.style.cursor = 'col-resize';
        if (shownOpen) {
          follow();
        }
      }

      samples = [...samples.filter((s) => e.timeStamp - s.at < 100), { x: e.clientX, at: e.timeStamp }];
      const next = dragSidebar(startWidth + e.clientX - startX, shownOpen);
      if (next.open) {
        paint(next.width);
      }

      if (next.open !== shownOpen) {
        // 过分界线的那一下用过渡动画收起或展开，动画放完再继续逐像素跟随。
        shownOpen = next.open;
        delete element?.dataset.resizing;
        clearTimeout(snapping);
        if (next.open) {
          snapping = setTimeout(follow, SNAP_MS);
        }

        setOpen(next.open);
      }
    };

    const finish = () => {
      clearTimeout(snapping);
      delete element?.dataset.resizing;
      document.documentElement.style.cursor = '';
      target.removeEventListener('pointermove', onMove);
      target.removeEventListener('pointerup', onUp);
      target.removeEventListener('pointercancel', onCancel);
      target.removeEventListener('lostpointercapture', onCancel);
      window.removeEventListener('keydown', onKeyDown, true);
      if (target.hasPointerCapture(pointerId)) {
        target.releasePointerCapture(pointerId);
      }

      stopDrag.current = null;
    };

    const onUp = (e: PointerEvent) => {
      if (e.pointerId !== pointerId) {
        return;
      }

      finish();
      if (!moved) {
        setOpen(!open);
        return;
      }

      const first = samples.find((s) => e.timeStamp - s.at < 100);
      const elapsed = first ? e.timeStamp - first.at : 0;
      const speed = first && elapsed > 12 ? ((e.clientX - first.x) / elapsed) * 1000 : 0;
      commit(settleSidebar(startWidth + e.clientX - startX, speed, width, shownOpen));
    };

    const onCancel = () => {
      finish();
      commit({ open, width });
    };

    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        onCancel();
      }
    };

    target.addEventListener('pointermove', onMove);
    target.addEventListener('pointerup', onUp);
    target.addEventListener('pointercancel', onCancel);
    target.addEventListener('lostpointercapture', onCancel);
    window.addEventListener('keydown', onKeyDown, true);
    stopDrag.current = finish;
  };

  const onKeyDown = (event: React.KeyboardEvent) => {
    const next = keyboardTarget(event.key, open, width);
    if (next) {
      event.preventDefault();
      commit(next);
    }
  };

  return (
    // 点击区大部分在侧栏外面，不盖住导航的滚动条。
    <div
      ref={handle}
      role='separator'
      tabIndex={0}
      aria-orientation='vertical'
      aria-label='调整侧栏宽度'
      aria-valuemin={SIDEBAR_ICON_WIDTH}
      aria-valuemax={SIDEBAR_MAX_WIDTH}
      aria-valuenow={open ? width : SIDEBAR_ICON_WIDTH}
      aria-valuetext={open ? `${width} 像素` : '已收起'}
      title={open ? '拖动调整宽度，点击收起' : '拖动或点击展开'}
      onPointerDown={startDrag}
      onKeyDown={onKeyDown}
      className='group/resizer absolute inset-y-0 -right-2.5 z-20 hidden w-3 cursor-col-resize touch-none outline-hidden select-none md:block'
    >
      <span
        aria-hidden
        className='bg-sidebar-border group-hover/resizer:bg-foreground/25 group-focus-visible/resizer:bg-ring group-active/resizer:bg-foreground/40 absolute top-1/2 left-0.5 h-8 w-1 -translate-x-1/2 -translate-y-1/2 rounded-full opacity-0 transition-[opacity,height,background-color] duration-150 group-hover/resizer:opacity-100 group-focus-visible/resizer:opacity-100 group-active/resizer:h-12 group-active/resizer:opacity-100 motion-reduce:transition-none pointer-coarse:bg-foreground/25 pointer-coarse:opacity-100'
      />
    </div>
  );
}

function keyboardTarget(key: string, open: boolean, width: number) {
  switch (key) {
    case 'ArrowLeft':
      return open ? (width <= SIDEBAR_MIN_WIDTH ? { open: false, width } : { open, width: clampSidebarWidth(width - SIDEBAR_KEYBOARD_STEP) }) : null;
    case 'ArrowRight':
      return open ? { open, width: clampSidebarWidth(width + SIDEBAR_KEYBOARD_STEP) } : { open: true, width };
    case 'Home':
      return { open: true, width: SIDEBAR_MIN_WIDTH };
    case 'End':
      return { open: true, width: SIDEBAR_MAX_WIDTH };
    case 'Enter':
    case ' ':
      return { open: !open, width };
    default:
      return null;
  }
}
