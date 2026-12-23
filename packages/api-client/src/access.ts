import type { ApprovalDto, SessionDto } from './generated';

/** 与后端 FeatureMatcher 相同的规则：精确、模块通配（tasks.*）、全部（*）。 */
export function isGranted(features: readonly string[], feature: string) {
  return features.some((grant) => grant === '*' || grant === feature || (grant.endsWith('.*') && feature.startsWith(grant.slice(0, -1))));
}

/**
 * 当前会话能否使用某项功能。角色授予了、但所属模块在当前空间停用的功能，后端同样会拒绝，界面上也不显示入口。
 */
export function sessionCan(session: SessionDto | undefined, feature: string) {
  return !!session && !session.disabledFeatures.includes(feature) && isGranted(session.features, feature);
}

/**
 * 当前成员能否处理这张审批单：有审批权限的都能处理；自己在对话里提交的，本人看过参数后可以自己确认。
 */
export function canDecideApproval(session: SessionDto | undefined, approval: Pick<ApprovalDto, 'requestedBy'>) {
  const own = approval.requestedBy.kind === 'user' && approval.requestedBy.id === session?.user.id;
  return sessionCan(session, own ? 'approvals.view' : 'approvals.decide');
}
