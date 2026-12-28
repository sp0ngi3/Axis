export type LoadLevel = 'Low' | 'Medium' | 'High';
export type ActivityStatus = 'Planned' | 'Completed' | 'Skipped' | 'Moved' | 'Cancelled';
export type GoalStatus = 'Active' | 'Paused' | 'Completed' | 'Archived';
export type GoalPriority = 'Primary' | 'Secondary' | 'Maintenance';
export type ProgressType = 'Manual' | 'MilestoneBased' | 'CountBased' | 'MetricBased' | 'Decay' | 'Streak' | 'Maintenance';
export type MilestoneType = 'Count' | 'Repetition' | 'Binary' | 'Metric' | 'Checklist';
export type MilestoneStatus = 'Active' | 'Completed' | 'Paused' | 'Archived';
export type MetricValueType = 'Number' | 'Percentage' | 'Duration' | 'Currency' | 'Rating' | 'Boolean';
export type RecurrenceFrequency = 'Daily' | 'Weekly' | 'Monthly';

export interface LifeArea {
  id: string;
  name: string;
  description: string;
  color: string;
  icon: string;
  priorityWeight: number;
  currentScore: number;
  targetScore: number;
  isActive: boolean;
}

export interface Goal {
  id: string;
  lifeAreaId: string;
  lifeAreaName: string;
  lifeAreaColor: string;
  title: string;
  description: string;
  status: GoalStatus;
  priority: GoalPriority;
  progressType: ProgressType;
  currentValue: number;
  targetValue: number;
  unit: string;
  targetDate?: string;
  maintenanceThreshold: number;
  maintenanceTargetPerWeek?: number | null;
  decayRatePercentPerWeek: number;
  milestones: Milestone[];
}

export interface GoalProgress {
  goal: Goal;
  baseProgress: number;
  decayedProgress: number;
  lastMaintainedAt?: string | null;
  firstTrackedAt?: string | null;
  maintenanceThreshold: number;
  maintenanceTargetPerWeek?: number | null;
  completedThisWeek: number;
  completedDays: number;
  trackingTargetDays?: number | null;
  journeyProgress?: number | null;
  currentStreakDays: number;
  longestStreakDays: number;
  decayGraceDays?: number;
  maintenanceSatisfied: boolean;
}

export interface Milestone {
  id: string;
  goalId: string;
  title: string;
  description: string;
  type: MilestoneType;
  currentValue: number;
  targetValue: number;
  unit: string;
  progress: number;
  sortOrder: number;
  status: MilestoneStatus;
  dueDate?: string;
}

export interface Activity {
  id: string;
  lifeAreaId: string;
  lifeAreaName: string;
  lifeAreaColor: string;
  goalId?: string;
  goalTitle?: string;
  milestoneId?: string | null;
  templateId?: string | null;
  title: string;
  description: string;
  plannedStartAt?: string;
  plannedEndAt?: string;
  actualStartAt?: string;
  actualEndAt?: string;
  durationMinutes: number;
  status: ActivityStatus;
  energyCost: LoadLevel;
  mentalLoad: LoadLevel;
  physicalLoad: LoadLevel;
  points: number;
  notes: string;
}

export interface ActivityTemplate {
  id: string;
  lifeAreaId: string;
  lifeAreaName: string;
  lifeAreaColor: string;
  goalId?: string | null;
  goalTitle?: string | null;
  title: string;
  description: string;
  defaultDurationMinutes: number;
  energyCost: LoadLevel;
  mentalLoad: LoadLevel;
  physicalLoad: LoadLevel;
  defaultPoints: number;
  isActive: boolean;
}

export interface RecurrenceRule {
  id: string;
  templateId: string;
  templateTitle: string;
  lifeAreaName: string;
  lifeAreaColor: string;
  frequency: RecurrenceFrequency;
  interval: number;
  daysOfWeek: string;
  startDate: string;
  endDate?: string | null;
}

export interface Metric {
  id: string;
  lifeAreaId?: string | null;
  goalId?: string | null;
  name: string;
  unit: string;
  valueType: MetricValueType;
  targetValue?: number | null;
  isActive: boolean;
  latestEntry?: MetricEntry | null;
}

export interface MetricEntry {
  id: string;
  metricId: string;
  value: number;
  recordedAt: string;
  notes: string;
}

export interface Countdown {
  id: string;
  title: string;
  description: string;
  targetAt: string;
  category: string;
  color: string;
  isPinned: boolean;
  isArchived: boolean;
  daysRemaining: number;
  hoursRemaining: number;
  minutesRemaining: number;
  totalDurationDays?: number;
  elapsedDays?: number;
  calendarMonths?: number;
  calendarDays?: number;
  isPast: boolean;
  createdAt?: string;
}

export interface PhysiqueEntry {
  id: string;
  recordedAt: string;
  age: number;
  sex: string;
  heightCm: number;
  weightKg: number;
  waistCm?: number | null;
  neckCm?: number | null;
  hipCm?: number | null;
  bodyFatPercentOverride?: number | null;
  estimatedBodyFatPercent?: number | null;
  fatMassKg?: number | null;
  leanMassKg?: number | null;
  muscleMassKg?: number | null;
  bmi?: number | null;
  ffmi?: number | null;
  moodScore: number;
  status: string;
  notes: string;
}

export interface MoodEntry {
  id: string; recordedAt: string; score: number; energy: number; stress: number; context: string; notes: string;
}

export interface DiaryEntry {
  id: string; occurredAt: string; title: string; body: string; tags: string;
}

export interface LifeLesson {
  id: string; title: string; content: string; category: string; source: string; isPinned: boolean; createdAt: string; updatedAt: string;
}

export interface FocusNote {
  id: string;
  title: string;
  content: string;
  label: string;
  color: string;
  isPinned: boolean;
  isArchived: boolean;
  createdAt: string;
  updatedAt: string;
}

export type JobApplicationStatus = 'Scouted' | 'Shortlisted' | 'Preparing' | 'Applied' | 'Interviewing' | 'Offer' | 'Accepted' | 'Rejected' | 'Withdrawn' | 'Archived';
export type JobWorkMode = 'OnSite' | 'Hybrid' | 'Remote' | 'Unknown';
export type JobStageStatus = 'Planned' | 'Preparing' | 'Scheduled' | 'Completed' | 'Cancelled';
export type VisaSponsorship = 'Unknown' | 'No' | 'Limited' | 'Yes';
export type LocationVisaSponsorship = 'Inherit' | VisaSponsorship;

export interface CompanyLocation {
  id: string;
  companyId: string;
  name: string;
  city: string;
  region: string;
  country: string;
  address: string;
  careersUrl: string;
  visaSponsorship: LocationVisaSponsorship;
  notes: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface Company {
  id: string;
  name: string;
  website: string;
  careersUrl: string;
  industry: string;
  companySize: string;
  headquarters: string;
  description: string;
  techStack: string;
  visaSponsorship: VisaSponsorship;
  visaNotes: string;
  relocationSupport: boolean;
  jobOffersChecked: boolean;
  jobOffersCheckedAt?: string | null;
  myFitRating: number;
  tier: string;
  targetRole: string;
  scoutingStatus: string;
  mainGap: string;
  compensationNotes: string;
  strategicValue: string;
  usaOpportunity: string;
  notes: string;
  isArchived: boolean;
  locations: CompanyLocation[];
  createdAt: string;
  updatedAt: string;
}

export interface JobPreparationItem {
  id: string;
  title: string;
  notes: string;
  isCompleted: boolean;
  completedAt?: string | null;
  sortOrder: number;
  createdAt: string;
  updatedAt: string;
}

export interface JobApplicationStage {
  id: string;
  title: string;
  status: JobStageStatus;
  focus: string;
  notes: string;
  scheduledAt?: string | null;
  completedAt?: string | null;
  sortOrder: number;
  checklist: JobPreparationItem[];
  createdAt: string;
  updatedAt: string;
}

export interface JobApplication {
  id: string;
  companyId?: string | null;
  companyLocationId?: string | null;
  companyName: string;
  positionTitle: string;
  status: JobApplicationStatus;
  workMode: JobWorkMode;
  employmentType: string;
  location: string;
  country: string;
  salaryMin?: number | null;
  salaryMax?: number | null;
  currency: string;
  desireRating: number;
  fitRating: number;
  priority: number;
  companyUrl: string;
  postingUrl: string;
  applicationUrl: string;
  source: string;
  contactName: string;
  contactEmail: string;
  jobDescription: string;
  roleRequirements: string;
  preparationTopics: string;
  notes: string;
  discoveredAt: string;
  appliedAt?: string | null;
  lastContactAt?: string | null;
  followUpAt?: string | null;
  deadlineAt?: string | null;
  decisionAt?: string | null;
  isArchived: boolean;
  stages: JobApplicationStage[];
  createdAt: string;
  updatedAt: string;
}

export interface SavingsEntry {
  id: string; recordedAt: string; amount: number; note: string;
}

export interface WishlistItem {
  id: string; name: string; description: string; price: number; priority: number; isPurchased: boolean; purchasedAt?: string | null; createdAt: string;
}

export type RoadmapItemStatus = 'Planned' | 'InProgress' | 'Completed' | 'Skipped';
export type RoadmapLayoutDirection = 'Vertical' | 'Horizontal';

export interface RoadmapItem {
  id: string;
  roadmapId: string;
  goalId?: string | null;
  goalTitle?: string | null;
  goalStatus?: GoalStatus | null;
  title: string;
  description: string;
  status: RoadmapItemStatus;
  targetDate?: string | null;
  sortOrder: number;
  dependencyIds: string[];
  createdAt: string;
  updatedAt: string;
}

export interface Roadmap {
  revision: string;
  id: string;
  title: string;
  description: string;
  color: string;
  layoutDirection: RoadmapLayoutDirection;
  isArchived: boolean;
  items: RoadmapItem[];
  completedItems: number;
  totalItems: number;
  createdAt: string;
  updatedAt: string;
}

export interface HistoryDay {
  date: string;
  timeline: Array<{ at: string; kind: string; title: string; detail: string }>;
}

export interface WikiPage {
  id: string;
  slug: string;
  title: string;
  category: string;
  summary: string;
  body: string;
  sources: string[];
  sortOrder: number;
}

export interface Review {
  id: string;
  type: 'Weekly' | 'Monthly';
  periodStart: string;
  periodEnd: string;
  summary: string;
  whatWorked: string;
  whatDidNotWork: string;
  nextFocus: string;
  insights: Array<{ id: string; message: string; severity: string }>;
}

export interface TodayDashboard {
  date: string;
  primaryGoal?: Goal;
  mainFocus?: Activity;
  supportTasks: Activity[];
  recoveryTask?: Activity;
  timeline: Activity[];
  recentDays: Array<{ date: string; isToday: boolean; activities: Activity[] }>;
  suggestion: string;
}

export interface Suggestion {
  kind: string;
  title: string;
  reason: string;
  activity?: Activity;
  goal?: Goal;
  lifeAreaId?: string;
}

export interface OverviewDashboard {
  activeGoals: number;
  completedThisWeek: number;
  primaryGoal?: Goal;
  message: string;
}

export interface BalanceRow {
  lifeAreaId: string;
  name: string;
  color: string;
  priorityWeight: number;
  minutes: number;
  hours: number;
  count: number;
  percent: number;
  targetPercent: number;
  plannedMinutes: number;
  completedMinutes: number;
  skippedMinutes: number;
  plannedCount: number;
  completedCount: number;
  skippedCount: number;
  attentionGapPercent: number;
  signal: 'Neglected' | 'Overloaded' | 'Balanced';
  days: BalanceDay[];
}

export interface BalanceDay {
  date: string;
  plannedMinutes: number;
  completedMinutes: number;
  skippedCount: number;
}

export interface BackupStatus {
  databaseExists: boolean;
  databasePath: string;
  backupDirectory: string;
  recentBackups: string[];
  dailyBackup?: {
    enabled: boolean;
    retentionCount: number;
    runAtLocalTime: string;
    timeZoneId: string;
    latestBackup: string | null;
  };
}

export interface AppInfo {
  status: 'healthy';
  app: string;
  version: string;
  runtime: string;
  database: 'ready';
  time: string;
}

export interface BackupValidation {
  isValid: boolean;
  message: string;
  manifest?: {
    appName: string;
    appVersion: string;
    schemaVersion: number;
    exportedAt: string;
    databaseFileName: string;
  } | null;
}

export interface BackupImportResult {
  imported: boolean;
  message: string;
  preImportBackupFileName?: string | null;
  validation: BackupValidation;
}
