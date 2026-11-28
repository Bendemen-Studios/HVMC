// Account-pool tenancy helpers shared by the launcher and tests.
export function accountOrganizationPredicate(organizationId) {
  return {
    sql: 'accounts.organization_id IS ?',
    params: [organizationId == null ? null : Number(organizationId)]
  };
}

export function canAccessAccount(account, organizationId) {
  const accountOrganizationId = account?.organization_id == null ? null : Number(account.organization_id);
  const requestedOrganizationId = organizationId == null ? null : Number(organizationId);
  return accountOrganizationId === requestedOrganizationId;
}
