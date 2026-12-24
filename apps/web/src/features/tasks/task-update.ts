'use client';

import { useMemo } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { PagedResultOfWorkItemDto, UpdateWorkItemRequest, WorkItemDto, WorkItemStatus } from '@ainative/api-client';
import { useSession } from '@/components/app/session-provider';
import { api } from '@/lib/api';
import { usePendingVariables } from '@/lib/pending';
import { queryKeys } from '@/lib/query-keys';

/**
 * 修改任务的请求：接口是整体更新，没改的字段沿用 item 里的值。
 * expectedUpdatedAt 默认取 item 的版本，期间被别人或智能体改过时后端返回 409，而不是用旧值覆盖。
 */
export function updateRequest(item: WorkItemDto, patch: Partial<UpdateWorkItemRequest> = {}): UpdateWorkItemRequest {
  return {
    title: item.title,
    description: item.description,
    status: item.status,
    priority: item.priority,
    assigneeAgentId: item.assigneeAgentId,
    assigneeUserId: item.assigneeUserId,
    projectId: item.projectId,
    milestoneId: item.milestoneId,
    startDate: item.startDate,
    dueDate: item.dueDate,
    expectedUpdatedAt: item.updatedAt,
    ...patch,
  };
}

/** 已关闭（完成或取消）的任务。 */
export function isClosed(status: WorkItemStatus) {
  return status === 'done' || status === 'cancelled';
}

interface StatusChange {
  task: WorkItemDto;
  status: WorkItemStatus;
}

const statusChangeKey = ['change-task-status'] as const;

/**
 * 在看板或列表里改任务状态。改动立即显示（见 usePendingStatus），失败（例如期间被别人改过）时自动复原，
 * 失败原因由全局提示说明。
 */
export function useChangeTaskStatus() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: statusChangeKey,
    // 按操作顺序逐个提交：同时发出时，后一次可能先到，最后留下的就是前一次的状态。
    scope: { id: 'change-task-status' },
    mutationFn: ({ task, status }: StatusChange) => {
      // 连续改同一个任务时，前一次已经产生新版本，从新版本改，否则会误报「已被别人修改」。
      const saved = queryClient.getQueryData<WorkItemDto>(queryKeys.savedWorkItem(task.id));
      const latest = saved && Date.parse(saved.updatedAt) >= Date.parse(task.updatedAt) ? saved : task;
      return api.workItems.update(task.id, updateRequest(latest, { status }));
    },
    onSuccess: (saved) => {
      queryClient.setQueryData(queryKeys.savedWorkItem(saved.id), saved);
      queryClient.setQueriesData<PagedResultOfWorkItemDto>(
        { queryKey: ['work-items'] },
        (list) => list && { ...list, items: list.items.map((task) => (task.id === saved.id ? saved : task)) },
      );
    },
    // 不等刷新完成：下一次改动紧接着就提交。
    onSettled: (_data, _error, { task }) => {
      void queryClient.invalidateQueries({ queryKey: ['work-items'] });
      void queryClient.invalidateQueries({ queryKey: queryKeys.workItem(task.id) });
    },
  });
}

/** 叠加还没保存完的状态变化。 */
export function usePendingStatus(tasks: WorkItemDto[] | undefined) {
  const changes = usePendingVariables<StatusChange>(statusChangeKey);
  return useMemo(() => {
    const pending = new Map(changes.map(({ task, status }) => [task.id, status]));
    return tasks?.map((task) => ({ ...task, status: pending.get(task.id) ?? task.status }));
  }, [tasks, changes]);
}

/**
 * 任务负责人的显示名称：智能体名称或成员姓名。看不到成员或智能体名单（没有对应权限）时显示「成员」「智能体」。
 */
export function useAssigneeNames() {
  const { can } = useSession();
  const members = useQuery({ queryKey: queryKeys.members, queryFn: ({ signal }) => api.members.list(signal), enabled: can('platform.members.view') });
  const agents = useQuery({ queryKey: queryKeys.agents, queryFn: ({ signal }) => api.agents.list(signal), enabled: can('agents.view') });

  return useMemo(() => {
    const people = new Map(members.data?.map((m) => [m.userId, m.displayName]));
    const bots = new Map(agents.data?.map((a) => [a.id, a.name]));
    return {
      members: members.data,
      agents: agents.data,
      name: (task: Pick<WorkItemDto, 'assigneeAgentId' | 'assigneeUserId'>) => {
        if (task.assigneeAgentId) {
          return bots.get(task.assigneeAgentId) ?? '智能体';
        }

        if (task.assigneeUserId) {
          return people.get(task.assigneeUserId) ?? '成员';
        }

        return undefined;
      },
    };
  }, [members.data, agents.data]);
}
