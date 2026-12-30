import { i18n } from './i18n.svelte'
export interface UserDto {
  id: string
  userName: string
  displayName: string
  role: string
}

export interface ManagedUserDto {
  id: string
  userName: string
  displayName: string
  role: 'ReadOnly' | 'Operator' | 'Admin'
  isActive: boolean
  createdAt: string
}

export interface OidcProviderDto {
  id: string
  displayName: string
}

export interface LoginResponse {
  token: string
  expiresAt: string
  user: UserDto
}

export interface DeviceDto {
  id: string
  name: string
  osFamily: 'Windows' | 'Linux'
  osName: string
  osVersion: string
  primaryUser: string | null
  orgUnit: string | null
  costCenter: string | null
  registeredAt: string
  lastSeenAt: string | null
  agentVersion: string | null
  /** Registered with the name of an existing device: in no group, gets nothing until approved. */
  approvalPending: boolean
  /** Host name the agent reports when it differs from the device name. */
  reportedName: string | null
  /** A new registration with this name takes the device over until then (once). */
  reinstallAllowedUntil: string | null
}

export interface AssignmentInput {
  primaryUser: string | null
  orgUnit: string | null
  costCenter: string | null
}

export type GroupField = 'Name' | 'OsFamily' | 'OsName' | 'OsVersion' | 'PrimaryUser' | 'OrgUnit' | 'CostCenter'
export type MatchOperator = 'Is' | 'StartsWith' | 'EndsWith' | 'Contains'
export type MatchMode = 'All' | 'Any'

export interface GroupRule {
  field: GroupField
  operator: MatchOperator
  value: string
}

export interface GroupInput {
  name: string
  description: string | null
  matchMode: MatchMode
  rules: GroupRule[]
  /** Catch-all group: only devices in no other group (that counts for catch-all groups). */
  isCatchAll: boolean
  /** Devices of this group are excluded from catch-all groups. */
  countsForCatchAll: boolean
}

export interface GroupDto extends GroupInput {
  id: string
  deviceCount: number
}

export interface TokenDto {
  id: string
  label: string
  createdAt: string
  expiresAt: string
  usedAt: string | null
  status: 'Active' | 'Used' | 'Expired'
  maxUses: number
  useCount: number
}

export type ApiKeyPermission = 'Enrollment' | 'DeviceDeletion'

export interface ApiKeyDto {
  id: string
  name: string
  permissions: ApiKeyPermission[]
  createdBy: string
  createdAt: string
  expiresAt: string | null
  lastUsedAt: string | null
  expired: boolean
}

/** Only returned once, on creation. */
export interface ApiKeyCreatedDto {
  id: string
  name: string
  key: string
  expiresAt: string | null
}

export interface TokenCreatedDto {
  id: string
  label: string
  token: string
  expiresAt: string
}

export interface JobDto {
  id: string
  deviceId: string
  type: string
  status: 'Pending' | 'Delivered' | 'Succeeded' | 'Failed'
  createdAt: string
  completedAt: string | null
  output: string | null
}

export type PackageKind = 'Psadt' | 'Winget' | 'Chocolatey' | 'Apt' | 'Rpm' | 'Flatpak' | 'Snap' | 'Script'

/** Package settings; which fields apply depends on the kind. */
export interface PackageSpec {
  identifier: string | null
  version: string | null
  scope: string | null
  source: string | null
  remote: string | null
  channel: string | null
  classic: boolean
  arguments: string | null
  /** PSADT and scripts: 'Windows' (default) or 'Linux'. */
  platform?: string | null
  /** APT only: environment variables, one NAME=value per line. */
  environment?: string | null
  /** Scripts only: bash (Linux) or PowerShell (Windows); all three are required. */
  installScript?: string | null
  uninstallScript?: string | null
  detectScript?: string | null
}

export interface SecretDto {
  name: string
  updatedAt: string
}

export interface PackageDto {
  id: string
  name: string
  description: string | null
  kind: PackageKind
  createdAt: string
  latestVersion: string | null
  versionCount: number
  spec: PackageSpec
}

export interface VersionDto {
  id: string
  version: string
  sizeBytes: number
  sha256: string | null
  notes: string | null
  uploadedAt: string
}

export interface PackageDetailDto {
  id: string
  name: string
  description: string | null
  kind: PackageKind
  createdAt: string
  spec: PackageSpec
  versions: VersionDto[]
  dependsOn: { id: string; name: string }[]
}

export type TargetKind = 'Device' | 'Group'
export type VersionPolicy = 'Latest' | 'Pinned'

export type RolloutMode = 'Percent' | 'Groups'

/** A stage of the tranche rollout: depending on the mode with a percentage or a subgroup. */
export interface RolloutStage {
  afterDays: number
  percent: number | null
  groupId: string | null
}

export interface Rollout {
  mode: RolloutMode
  stages: RolloutStage[]
}

export interface RolloutStatus {
  stagesReached: number
  stagesTotal: number
  releasedPercent: number | null
}

export type AssignmentIntent = 'Install' | 'Uninstall'

export interface AssignmentDto {
  id: string
  packageId: string
  targetKind: TargetKind
  target: string
  targetName: string | null
  versionPolicy: VersionPolicy
  pinnedVersionId: string | null
  createdAt: string
  rollout: Rollout | null
  rolloutStatus: RolloutStatus | null
  intent: AssignmentIntent
}

export interface ProfileDto {
  id: string
  name: string
  description: string | null
  itemCount: number
  createdAt: string
}

export interface ProfileItemDto {
  packageId: string
  packageName: string
  packageKind: PackageKind
  position: number
  versionPolicy: VersionPolicy
  pinnedVersionId: string | null
}

export interface ProfileDetailDto {
  id: string
  name: string
  description: string | null
  createdAt: string
  items: ProfileItemDto[]
}

export interface ProfileItemInput {
  packageId: string
  versionPolicy: VersionPolicy
  pinnedVersionId: string | null
}

export interface ProfileAssignmentDto {
  id: string
  profileId: string
  targetKind: TargetKind
  target: string
  targetName: string | null
  createdAt: string
  rollout: Rollout | null
  rolloutStatus: RolloutStatus | null
}

export interface SoftwareAssignmentInput {
  packageId: string
  targetKind: TargetKind
  target: string
  versionPolicy: VersionPolicy
  pinnedVersionId: string | null
  rollout: Rollout | null
  intent: AssignmentIntent
}

export interface CountDto {
  name: string
  count: number
}

export interface SilentDeviceDto {
  id: string
  name: string
  osName: string
  lastSeenAt: string | null
  registeredAt: string
}

export interface DeviceStatsDto {
  total: number
  online: number
  silent: number
  neverSeen: number
  byOs: CountDto[]
  byAgentVersion: CountDto[]
  silentDevices: SilentDeviceDto[]
}

export interface PackageStatsDto {
  packageId: string
  name: string
  installed: number
  inProgress: number
  failed: number
}

export interface FailureDto {
  installationId: string
  deviceId: string
  deviceName: string | null
  packageId: string
  packageName: string
  removal: boolean
  attempts: number
  message: string | null
  updatedAt: string
}

export interface SoftwareStatsDto {
  packages: number
  assignments: number
  installations: {
    installed: number
    pending: number
    running: number
    failed: number
    removing: number
    removalFailed: number
  }
  perPackage: PackageStatsDto[]
  failures: FailureDto[]
}

export interface DeviceProfileItemDto {
  position: number
  packageId: string
  packageName: string
  status: string
  targetVersion: string | null
  installedVersion: string | null
  attempts: number
  message: string | null
  updatedAt: string | null
}

export interface DeviceProfileDto {
  profileId: string
  profileName: string
  source: 'Device' | 'Group'
  sourceName: string | null
  items: DeviceProfileItemDto[]
}

export interface InstallationDto {
  id: string
  deviceId: string
  deviceName: string | null
  packageId: string
  packageName: string
  targetVersion: string | null
  installedVersion: string | null
  status: 'Pending' | 'Running' | 'Installed' | 'Failed' | 'Removed'
  attempts: number
  message: string | null
  updatedAt: string
  removal: boolean
  waitingFor: string[] | null
  /** Packages on the device that directly require this one (device view only). */
  neededBy: string[] | null
  /** Required packages that ODM does not install on this device (device view only). */
  skippedDependencies: { name: string; reason: 'platform' | 'noVersion' }[] | null
}

export type UpdateMode = 'SecurityOnly' | 'All'
export type RebootBehavior = 'Never' | 'IfRequired'
export type WeekDay = 'Monday' | 'Tuesday' | 'Wednesday' | 'Thursday' | 'Friday' | 'Saturday' | 'Sunday'

export interface UpdatePolicyInput {
  name: string
  description: string | null
  mode: UpdateMode
  reboot: RebootBehavior
}

export interface UpdatePolicyDto extends UpdatePolicyInput {
  id: string
}

export interface MaintenanceWindowInput {
  name: string
  days: WeekDay[]
  startMinutes: number
  durationMinutes: number
  timeZoneId: string
}

export interface MaintenanceWindowDto extends MaintenanceWindowInput {
  id: string
}

export interface OsAssignmentDto {
  id: string
  scope: 'Policy' | 'Window'
  parentId: string
  targetKind: 'Device' | 'Group'
  target: string
  targetName: string | null
}

export interface UpdateHistoryItemDto {
  runId: string | null
  deviceId: string
  deviceName: string | null
  title: string
  status: 'Queued' | 'Succeeded' | 'Failed'
  at: string
  viaOdm: boolean
}

export interface UpdateHistoryPageDto {
  total: number
  items: UpdateHistoryItemDto[]
}

export interface UpdateRunDto {
  id: string
  deviceId: string
  deviceName: string | null
  windowName: string | null
  occurrenceStart: string
  status: 'Queued' | 'Succeeded' | 'Failed'
  installed: number | null
  failed: number | null
  rebootRequired: boolean
  rebooting: boolean
  message: string | null
  createdAt: string
  completedAt: string | null
}

export interface PagedResult<T> {
  items: T[]
  total: number
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    /** First error message from the server (for validation errors), otherwise undefined. */
    public readonly detail?: string,
  ) {
    super(`HTTP ${status}`)
  }
}

/** Reads the first message from an ASP.NET ProblemDetails response (errors: { field: [message] }). */
function firstProblemMessage(text: string): string | undefined {
  try {
    const body = JSON.parse(text) as { errors?: Record<string, string[]> }
    const message = body.errors ? Object.values(body.errors)[0]?.[0] : undefined
    return message ? i18n.server(message) : undefined
  } catch {
    return undefined
  }
}

let tokenProvider: () => string | null = () => null
let unauthorizedHandler: () => void = () => {}

export function configureApi(options: { token: () => string | null; onUnauthorized: () => void }) {
  tokenProvider = options.token
  unauthorizedHandler = options.onUnauthorized
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  if (typeof init.body === 'string') headers.set('Content-Type', 'application/json')
  const token = tokenProvider()
  if (token) headers.set('Authorization', `Bearer ${token}`)

  const response = await fetch(`/api${path}`, { ...init, headers })

  if (response.status === 401 && token) unauthorizedHandler()
  if (!response.ok) throw new ApiError(response.status, firstProblemMessage(await response.text()))
  if (response.status === 204) return undefined as T

  return (await response.json()) as T
}

/** Upload with progress display (fetch cannot report upload progress). */
export function uploadVersion(
  packageId: string,
  version: string,
  notes: string,
  file: File,
  onProgress: (fraction: number) => void,
): Promise<VersionDto> {
  return new Promise((resolve, reject) => {
    const form = new FormData()
    form.set('version', version)
    form.set('notes', notes)
    form.set('file', file)

    const xhr = new XMLHttpRequest()
    xhr.open('POST', `/api/software/packages/${packageId}/versions`)
    xhr.setRequestHeader('Accept', 'application/json')
    const token = tokenProvider()
    if (token) xhr.setRequestHeader('Authorization', `Bearer ${token}`)

    xhr.upload.onprogress = (e) => {
      if (e.lengthComputable) onProgress(e.loaded / e.total)
    }
    xhr.onload = () => {
      if (xhr.status === 401) unauthorizedHandler()
      if (xhr.status >= 200 && xhr.status < 300) resolve(JSON.parse(xhr.responseText) as VersionDto)
      else reject(new ApiError(xhr.status, firstProblemMessage(xhr.responseText)))
    }
    xhr.onerror = () => reject(new ApiError(0))
    xhr.send(form)
  })
}

export interface AgentPackageDto {
  platform: string
  version: string
  fileName: string
  size: number
  sha256: string
  url: string
}

export interface AgentPackagesDto {
  serverUrl: string
  packages: AgentPackageDto[]
}

export interface AuditEntryDto {
  id: string
  timestamp: string
  actor: string
  role: string | null
  action: string
  target: string | null
  outcome: string
  statusCode: number | null
  ipAddress: string | null
  details: string | null
}

export interface AuditPageDto {
  total: number
  items: AuditEntryDto[]
}

export interface DeviceGroupRefDto {
  id: string
  name: string
  description: string | null
}

export interface NetworkAdapterDto {
  name: string
  macAddress: string | null
  addresses: string[]
}

export interface DiskDto {
  name: string
  totalBytes: number
  freeBytes: number
}

export interface HardwareDto {
  collectedAt: string
  lastUser?: string | null
  lastLoginAt?: string | null
  bootTime?: string | null
  network?: NetworkAdapterDto[]
  disks?: DiskDto[]
  manufacturer: string | null
  model: string | null
  cpu: string | null
  cpuCores: number | null
  memoryBytes: number | null
  architecture: string | null
  diskTotalBytes: number | null
  diskFreeBytes: number | null
}

export interface InstalledProgramDto {
  name: string
  version: string | null
  publisher: string | null
}

export interface DeviceInventoryDto {
  hardware: HardwareDto | null
  software: InstalledProgramDto[]
}

export interface SoftwareSummaryDto {
  name: string
  version: string | null
  devices: number
}

export interface SoftwareRowDto {
  deviceId: string
  deviceName: string
  name: string
  version: string | null
  publisher: string | null
}

export interface MissingSoftwareDto {
  deviceId: string
  deviceName: string
  osName: string
  collectedAt: string
}

export interface ComplianceRowDto {
  deviceId: string
  deviceName: string
  packageId: string
  packageName: string
  reason: string
  targetVersion: string | null
  installedVersion: string | null
  attempts: number
  updatedAt: string
}

export interface ComplianceDto {
  total: number
  deviating: number
  byReason: Record<string, number>
  rows: ComplianceRowDto[]
}

export interface SentAlertDto {
  id: string
  type: string
  deviceName: string | null
  subject: string
  detail: string
  sentAt: string
  channels: string
}

export interface NotificationsDto {
  enabled: boolean
  channels: { name: string; configured: boolean }[]
  events: string[]
  recent: SentAlertDto[]
}

export interface ChannelResultDto {
  channel: string
  success: boolean
  error: string | null
}

export type BannerColor = 'red' | 'orange' | 'yellow' | 'green' | 'blue' | 'gray'

export interface BannerDto {
  text: string | null
  color: BannerColor
}

export interface SystemInfoDto {
  version: string
  runtime: string
  databaseProvider: string
}

export const api = {
  audit: (filter: { from?: string; actor?: string; outcome?: string; text?: string }) => {
    const query = new URLSearchParams({ take: '500' })
    for (const [key, value] of Object.entries(filter)) if (value) query.set(key, value)
    return request<AuditPageDto>(`/audit?${query}`)
  },
  deviceInventory: (id: string) => request<DeviceInventoryDto>(`/inventory/devices/${id}`),
  softwareSummary: (name: string) => request<SoftwareSummaryDto[]>(`/inventory/software/summary?${new URLSearchParams({ name, take: '500' })}`),
  softwareRows: (name: string, version: string | null) => {
    const query = new URLSearchParams({ name, take: '500' })
    if (version) query.set('version', version)
    return request<SoftwareRowDto[]>(`/inventory/software?${query}`)
  },
  softwareMissing: (name: string) => request<MissingSoftwareDto[]>(`/inventory/software/missing?${new URLSearchParams({ name, take: '500' })}`),
  compliance: (reason: string) => request<ComplianceDto>(`/software/compliance?${new URLSearchParams(reason ? { reason } : {})}`),
  notifications: () => request<NotificationsDto>('/notifications'),
  notificationsTest: () => request<ChannelResultDto[]>('/notifications/test', { method: 'POST' }),
  systemInfo: () => request<SystemInfoDto>('/system/info'),
  banner: () => request<BannerDto>('/system/banner'),
  device: (id: string) => request<DeviceDto>(`/devices/${id}`),
  deviceGroups: (id: string) => request<DeviceGroupRefDto[]>(`/devices/${id}/groups`),
  deviceInstallations: (id: string) => request<InstallationDto[]>(`/software/installations/by-device?deviceId=${id}`),
  deviceProfiles: (id: string) => request<DeviceProfileDto[]>(`/software/profile-assignments/by-device?deviceId=${id}`),
  agentPackages: () => request<AgentPackagesDto>('/agent/packages'),
  login: (userName: string, password: string) =>
    request<LoginResponse>('/auth/login', { method: 'POST', body: JSON.stringify({ userName, password }) }),
  me: () => request<UserDto>('/auth/me'),
  users: () => request<ManagedUserDto[]>('/users'),
  createUser: (userName: string, displayName: string, password: string, role: string) =>
    request<ManagedUserDto>('/users', { method: 'POST', body: JSON.stringify({ userName, displayName, password, role }) }),
  updateUser: (id: string, displayName: string, role: string, isActive: boolean) =>
    request<ManagedUserDto>(`/users/${id}`, { method: 'PUT', body: JSON.stringify({ displayName, role, isActive }) }),
  setUserPassword: (id: string, password: string) =>
    request<void>(`/users/${id}/password`, { method: 'POST', body: JSON.stringify({ password }) }),
  deleteUser: (id: string) => request<void>(`/users/${id}`, { method: 'DELETE' }),
  /** Ends all other sessions of the user; returns the new session for this one. */
  changePassword: (currentPassword: string, newPassword: string) =>
    request<LoginResponse>('/auth/password', { method: 'POST', body: JSON.stringify({ currentPassword, newPassword }) }),
  oidcProviders: () => request<OidcProviderDto[]>('/auth/oidc/providers'),
  /** User for a freshly obtained token (the session is not set yet at this point). */
  meWithToken: async (token: string): Promise<UserDto> => {
    const response = await fetch('/api/auth/me', {
      headers: { Accept: 'application/json', Authorization: `Bearer ${token}` },
    })
    if (!response.ok) throw new ApiError(response.status)
    return (await response.json()) as UserDto
  },
  devices: (options: { search?: string; groupId?: string; skip?: number; take?: number } = {}) => {
    const query = new URLSearchParams()
    if (options.search) query.set('search', options.search)
    if (options.groupId) query.set('groupId', options.groupId)
    query.set('skip', String(options.skip ?? 0))
    query.set('take', String(options.take ?? 100))
    return request<PagedResult<DeviceDto>>(`/devices?${query}`)
  },
  /** Deletes the device and everything stored about it; its agent loses access. */
  deleteDevice: (id: string) => request<void>(`/devices/${id}`, { method: 'DELETE' }),
  setReinstall: (id: string, allowed: boolean) =>
    request<DeviceDto>(`/devices/${id}/reinstall`, { method: 'PUT', body: JSON.stringify({ allowed }) }),
  approveDevice: (id: string) => request<DeviceDto>(`/devices/${id}/approve`, { method: 'POST' }),
  acceptDeviceName: (id: string) => request<DeviceDto>(`/devices/${id}/accept-name`, { method: 'POST' }),
  updateAssignment: (id: string, input: AssignmentInput) =>
    request<DeviceDto>(`/devices/${id}/assignment`, { method: 'PUT', body: JSON.stringify(input) }),

  deviceStats: (silentHours: number) => request<DeviceStatsDto>(`/devices/stats?silentHours=${silentHours}`),
  softwareStats: () => request<SoftwareStatsDto>('/software/stats'),

  apiKeys: () => request<ApiKeyDto[]>('/api-keys'),
  createApiKey: (name: string, validDays: number | null, permissions: ApiKeyPermission[]) =>
    request<ApiKeyCreatedDto>('/api-keys', { method: 'POST', body: JSON.stringify({ name, validDays, permissions }) }),
  deleteApiKey: (id: string) => request<void>(`/api-keys/${id}`, { method: 'DELETE' }),
  registrationTokens: () => request<TokenDto[]>('/agents/tokens'),
  createRegistrationToken: (label: string, validHours: number, maxUses: number) =>
    request<TokenCreatedDto>('/agents/tokens', { method: 'POST', body: JSON.stringify({ label, validHours, maxUses }) }),
  deleteRegistrationToken: (id: string) => request<void>(`/agents/tokens/${id}`, { method: 'DELETE' }),

  resetDeviceCertificate: (deviceId: string) =>
    request<void>(`/agents/devices/${deviceId}/certificate`, { method: 'DELETE' }),

  jobs: (deviceId: string) => request<JobDto[]>(`/agents/jobs?deviceId=${deviceId}`),
  createJob: (deviceId: string, type: string) =>
    request<JobDto>('/agents/jobs', { method: 'POST', body: JSON.stringify({ deviceId, type }) }),

  packages: () => request<PackageDto[]>('/software/packages'),
  package: (id: string) => request<PackageDetailDto>(`/software/packages/${id}`),
  createPackage: (name: string, description: string | null, kind: PackageKind, spec: PackageSpec) =>
    request<PackageDto>('/software/packages', {
      method: 'POST',
      body: JSON.stringify({ name, description, kind, spec }),
    }),
  /** Starts the browser's own download of a PSADT version via a short-lived link (no size limit from memory). */
  downloadVersion: async (packageId: string, versionId: string) => {
    const link = await request<{ url: string; expiresAt: string }>(
      `/software/packages/${packageId}/versions/${versionId}/download-link`,
      { method: 'POST' },
    )
    const a = document.createElement('a')
    a.href = `/api${link.url}`
    a.rel = 'noopener'
    document.body.appendChild(a)
    a.click()
    a.remove()
  },
  deleteVersion: (packageId: string, versionId: string) =>
    request<void>(`/software/packages/${packageId}/versions/${versionId}`, { method: 'DELETE' }),
  updatePackage: (id: string, description: string | null, spec: PackageSpec, name?: string, dependsOn?: string[]) =>
    request<void>(`/software/packages/${id}`, { method: 'PUT', body: JSON.stringify({ description, spec, name, dependsOn }) }),

  secrets: () => request<SecretDto[]>('/software/secrets'),
  setSecret: (name: string, value: string) =>
    request<void>(`/software/secrets/${encodeURIComponent(name)}`, { method: 'PUT', body: JSON.stringify({ value }) }),
  deleteSecret: (name: string) => request<void>(`/software/secrets/${encodeURIComponent(name)}`, { method: 'DELETE' }),
  deletePackage: (id: string) => request<void>(`/software/packages/${id}`, { method: 'DELETE' }),

  assignments: (packageId: string) => request<AssignmentDto[]>(`/software/assignments?packageId=${packageId}`),
  createAssignment: (input: SoftwareAssignmentInput) =>
    request<AssignmentDto>('/software/assignments', { method: 'POST', body: JSON.stringify(input) }),
  updatePackageAssignment: (
    id: string,
    versionPolicy: VersionPolicy,
    pinnedVersionId: string | null,
    rollout: Rollout | null,
    intent: AssignmentIntent,
  ) =>
    request<void>(`/software/assignments/${id}`, {
      method: 'PUT',
      body: JSON.stringify({ versionPolicy, pinnedVersionId, rollout, intent }),
    }),
  deleteAssignment: (id: string) => request<void>(`/software/assignments/${id}`, { method: 'DELETE' }),

  profiles: () => request<ProfileDto[]>('/software/profiles'),
  profile: (id: string) => request<ProfileDetailDto>(`/software/profiles/${id}`),
  createProfile: (name: string, description: string | null, items: ProfileItemInput[]) =>
    request<ProfileDetailDto>('/software/profiles', {
      method: 'POST',
      body: JSON.stringify({ name, description, items }),
    }),
  updateProfile: (id: string, description: string | null, items: ProfileItemInput[], name?: string) =>
    request<ProfileDetailDto>(`/software/profiles/${id}`, {
      method: 'PUT',
      body: JSON.stringify({ description, items, name }),
    }),
  deleteProfile: (id: string) => request<void>(`/software/profiles/${id}`, { method: 'DELETE' }),
  profileAssignments: (profileId: string) =>
    request<ProfileAssignmentDto[]>(`/software/profile-assignments?profileId=${profileId}`),
  createProfileAssignment: (profileId: string, targetKind: TargetKind, target: string, rollout: Rollout | null) =>
    request<ProfileAssignmentDto>('/software/profile-assignments', {
      method: 'POST',
      body: JSON.stringify({ profileId, targetKind, target, rollout }),
    }),
  deleteProfileAssignment: (id: string) => request<void>(`/software/profile-assignments/${id}`, { method: 'DELETE' }),

  installations: (packageId: string) => request<InstallationDto[]>(`/software/installations?packageId=${packageId}`),
  retryInstallation: (id: string) => request<void>(`/software/installations/${id}/retry`, { method: 'POST' }),

  osPolicies: () => request<UpdatePolicyDto[]>('/os-updates/policies'),
  createOsPolicy: (input: UpdatePolicyInput) =>
    request<UpdatePolicyDto>('/os-updates/policies', { method: 'POST', body: JSON.stringify(input) }),
  updateOsPolicy: (id: string, input: UpdatePolicyInput) =>
    request<UpdatePolicyDto>(`/os-updates/policies/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  deleteOsPolicy: (id: string) => request<void>(`/os-updates/policies/${id}`, { method: 'DELETE' }),

  osWindows: () => request<MaintenanceWindowDto[]>('/os-updates/windows'),
  createOsWindow: (input: MaintenanceWindowInput) =>
    request<MaintenanceWindowDto>('/os-updates/windows', { method: 'POST', body: JSON.stringify(input) }),
  updateOsWindow: (id: string, input: MaintenanceWindowInput) =>
    request<MaintenanceWindowDto>(`/os-updates/windows/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  deleteOsWindow: (id: string) => request<void>(`/os-updates/windows/${id}`, { method: 'DELETE' }),

  osAssignments: (scope: 'Policy' | 'Window', parentId: string) =>
    request<OsAssignmentDto[]>(`/os-updates/assignments?scope=${scope}&parentId=${parentId}`),
  createOsAssignment: (scope: 'Policy' | 'Window', parentId: string, targetKind: 'Device' | 'Group', target: string) =>
    request<OsAssignmentDto>('/os-updates/assignments', {
      method: 'POST',
      body: JSON.stringify({ scope, parentId, targetKind, target }),
    }),
  deleteOsAssignment: (id: string) => request<void>(`/os-updates/assignments/${id}`, { method: 'DELETE' }),

  osRuns: (options: { deviceId?: string; take?: number } = {}) => {
    const query = new URLSearchParams()
    if (options.deviceId) query.set('deviceId', options.deviceId)
    query.set('take', String(options.take ?? 100))
    return request<UpdateRunDto[]>(`/os-updates/runs?${query}`)
  },
  osHistory: (options: { deviceId?: string; q?: string; take?: number } = {}) => {
    const query = new URLSearchParams()
    if (options.deviceId) query.set('deviceId', options.deviceId)
    if (options.q) query.set('q', options.q)
    query.set('take', String(options.take ?? 500))
    return request<UpdateHistoryPageDto>(`/os-updates/history?${query}`)
  },
  runOsUpdatesNow: (deviceId: string) => request<void>(`/os-updates/devices/${deviceId}/run`, { method: 'POST' }),

  groups: () => request<GroupDto[]>('/groups'),
  createGroup: (input: GroupInput) => request<GroupDto>('/groups', { method: 'POST', body: JSON.stringify(input) }),
  updateGroup: (id: string, input: GroupInput) =>
    request<GroupDto>(`/groups/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  deleteGroup: (id: string) => request<void>(`/groups/${id}`, { method: 'DELETE' }),
  /** `id`: the group being edited, so that it is not counted as one of the "other" groups. */
  previewGroup: (input: GroupInput, id?: string | null) =>
    request<PagedResult<DeviceDto>>(`/groups/preview${id ? `?id=${encodeURIComponent(id)}` : ''}`, {
      method: 'POST',
      body: JSON.stringify(input),
    }),
}

/** Downloads a report as CSV (the Authorization header rules out a plain link). */
export interface TransferRef {
  kind: string
  name: string
}

export interface TransferEntryDto extends TransferRef {
  description: string | null
  requires: TransferRef[]
}

export type TransferState = 'New' | 'Changed' | 'Unchanged' | 'Blocked'

export interface TransferNote {
  code: string
  detail: string | null
}

export interface TransferPreviewEntryDto extends TransferRef {
  state: TransferState
  requires: TransferRef[]
  changes: TransferNote[]
  problems: TransferNote[]
}

export interface TransferPreviewDto {
  odmVersion: string | null
  exportedAt: string | null
  entries: TransferPreviewEntryDto[]
}

export interface TransferResultDto extends TransferRef {
  outcome: 'created' | 'updated' | 'unchanged' | 'skipped' | 'failed'
  message: string | null
}

export const transferApi = {
  catalog: () => request<TransferEntryDto[]>('/transfer/catalog'),
  preview: (file: File) => {
    const form = new FormData()
    form.set('file', file)
    return request<TransferPreviewDto>('/transfer/preview', { method: 'POST', body: form })
  },
  import: (file: File, selection: TransferRef[]) => {
    const form = new FormData()
    form.set('file', file)
    form.set('selection', JSON.stringify(selection))
    return request<{ results: TransferResultDto[] }>('/transfer/import', { method: 'POST', body: form })
  },
  /** Downloads the bundle with the selected objects (file name from the server). */
  async export(items: TransferRef[]): Promise<void> {
    const token = tokenProvider()
    const response = await fetch('/api/transfer/export', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      body: JSON.stringify({ items }),
    })
    if (response.status === 401 && token) unauthorizedHandler()
    if (!response.ok) throw new ApiError(response.status, firstProblemMessage(await response.text()))
    const disposition = response.headers.get('Content-Disposition') ?? ''
    const fileName = /filename="?([^";]+)"?/.exec(disposition)?.[1] ?? 'odm-export.zip'
    const url = URL.createObjectURL(await response.blob())
    const link = document.createElement('a')
    link.href = url
    link.download = fileName
    link.click()
    URL.revokeObjectURL(url)
  },
}

export async function downloadCsv(path: string, params: Record<string, string | null | undefined>, fileName: string): Promise<void> {
  const query = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) if (value) query.set(key, value)
  const token = tokenProvider()
  const response = await fetch(`/api${path}?${query}`, {
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  })
  if (response.status === 401 && token) unauthorizedHandler()
  if (!response.ok) throw new ApiError(response.status)
  const url = URL.createObjectURL(await response.blob())
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  link.click()
  URL.revokeObjectURL(url)
}

export const downloadSoftwareCsv = (name: string, version: string | null) =>
  downloadCsv('/inventory/software.csv', { name, version }, 'installed-software.csv')
