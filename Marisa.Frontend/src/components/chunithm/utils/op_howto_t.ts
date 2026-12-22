export type PossessionTierKey = 'silver' | 'gold' | 'platinum' | 'rainbow' | 'rainbow_extreme';

export interface OpHowToTierItem {
    key: PossessionTierKey | string;
    name: string;
    shortName: string;
    requiredRating: number;
    ratingNote?: string | null;
    requiredRank: string;
    requiredMinScore: number;
    requiredOpPercent?: number | null;
    conditionSummary?: string | null;
}

export interface OpHowToMissingChart {
    songId: number;
    title: string;
    levelIndex: number;
    levelLabel?: string;
    constant: number;
    score: number;
    rank?: string;
}

export interface OpHowToNextTierPlan {
    tier: OpHowToTierItem;
    ratingMet: boolean;
    requiredRating: number;
    ratingGap: number;
    ratingAdvisory?: boolean;
    missingRankChartCount: number;
    sampleMissingCharts: OpHowToMissingChart[];
    targetOpPercent?: number | null;
    targetOpValue?: number | null;
    opNeeded: number;
    opMet: boolean;
    minAjcCharts: number;
    maxAjcCharts: number;
    canReachWithoutAjc: boolean;
    minAjCharts: number;
    maxAjCharts: number;
}

export interface OpHowToRankCounts {
    s: number;
    sp: number;
    ss: number;
    ssp: number;
    sss: number;
    sssp: number;
    fc?: number;
    aj: number;
    ajc: number;
}

export interface OpHowToData {
    nickname: string;
    qq?: number | string | null;
    avatarUrl?: string | null;
    dataSource?: string | null;
    currentRating: number;
    currentOp: number;
    maxOp: number;
    opPercent: number;
    totalMuCharts: number;
    totalOpSongs?: number;
    minRankAchieved: string;
    rankCounts: OpHowToRankCounts;
    achievedTiers: OpHowToTierItem[];
    nextTier: OpHowToNextTierPlan | null;
    remainingUnachievedTiers: OpHowToTierItem[];
}

function pick<T = unknown>(obj: Record<string, unknown>, ...keys: string[]): T | undefined {
    for (const k of keys) {
        if (obj[k] !== undefined && obj[k] !== null) return obj[k] as T;
    }
    return undefined;
}

function asNum(val: unknown, fallback = 0): number {
    const n = Number(val);
    return Number.isFinite(n) ? n : fallback;
}

function asBool(val: unknown, fallback = false): boolean {
    if (typeof val === 'boolean') return val;
    if (typeof val === 'number') return val !== 0;
    if (typeof val === 'string') return val.toLowerCase() === 'true';
    return fallback;
}

export function normalizeTierKey(rawKey?: string | null, name?: string | null): PossessionTierKey {
    const s = `${rawKey ?? ''} ${name ?? ''}`.toLowerCase();
    if (s.includes('extreme') || s.includes('极') || s.includes('極')) return 'rainbow_extreme';
    if (s.includes('rainbow') || s.includes('虹') || s.includes('彩')) return 'rainbow';
    if (s.includes('platinum') || s.includes('铂') || s.includes('鉑') || s.includes('白金')) return 'platinum';
    if (s.includes('gold') || s.includes('金')) return 'gold';
    return 'silver';
}

function normalizeTierItem(raw: unknown): OpHowToTierItem {
    const obj = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
    const name = String(pick(obj, 'name', 'Name', 'displayName', 'DisplayName') ?? '银底板');
    const key = normalizeTierKey(
        String(pick(obj, 'key', 'Key', 'id', 'Id', 'tier', 'Tier') ?? ''),
        name
    );
    const defaultShort: Record<PossessionTierKey, string> = {
        silver: '銀',
        gold: '金',
        platinum: '鉑',
        rainbow: '虹',
        rainbow_extreme: '虹(極)',
    };
    const shortName = String(pick(obj, 'shortName', 'short_name', 'ShortName', 'shortBadge', 'short_badge', 'ShortBadge') ?? defaultShort[key]);
    const requiredRating = asNum(pick(obj, 'requiredRating', 'required_rating', 'RequiredRating'), key === 'rainbow_extreme' ? 17.0 : 16.0);
    const ratingNoteRaw = pick<string>(obj, 'ratingNote', 'rating_note', 'RatingNote');
    const requiredRank = String(pick(obj, 'requiredRank', 'required_rank', 'RequiredRank', 'requiredMinRank', 'required_min_rank', 'RequiredMinRank') ?? 'S');
    const requiredMinScore = asNum(pick(obj, 'requiredMinScore', 'required_min_score', 'RequiredMinScore'), 975000);
    const reqOpRaw = pick(obj, 'requiredOpPercent', 'required_op_percent', 'RequiredOpPercent');
    const requiredOpPercent = reqOpRaw == null ? null : asNum(reqOpRaw);
    const conditionSummary = pick<string>(obj, 'conditionSummary', 'condition_summary', 'ConditionSummary', 'briefCondition', 'brief_condition', 'BriefCondition') ?? null;

    return {
        key,
        name,
        shortName,
        requiredRating,
        ratingNote: ratingNoteRaw ?? null,
        requiredRank,
        requiredMinScore,
        requiredOpPercent,
        conditionSummary,
    };
}

function normalizeMissingChart(raw: unknown): OpHowToMissingChart {
    const obj = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
    const levelIndex = asNum(pick(obj, 'levelIndex', 'level_index', 'LevelIndex', 'levelIdx', 'LevelIdx'), 3);
    const defaultLabel = levelIndex === 4 ? 'ULTIMA' : levelIndex === 3 ? 'MASTER' : levelIndex === 2 ? 'EXPERT' : 'MASTER';
    return {
        songId: asNum(pick(obj, 'songId', 'song_id', 'SongId', 'mid', 'Mid'), 0),
        title: String(pick(obj, 'title', 'Title') ?? '未知曲目'),
        levelIndex,
        levelLabel: String(pick(obj, 'levelLabel', 'level_label', 'LevelLabel', 'levelName', 'level_name', 'LevelName') ?? defaultLabel),
        constant: asNum(pick(obj, 'constant', 'Constant', 'ds', 'Ds'), 0),
        score: asNum(pick(obj, 'score', 'Score', 'achievement', 'Achievement'), 0),
        rank: pick<string>(obj, 'rank', 'Rank'),
    };
}

function normalizeNextTier(raw: unknown): OpHowToNextTierPlan | null {
    if (!raw || typeof raw !== 'object') return null;
    const obj = raw as Record<string, unknown>;
    const tierRaw = pick(obj, 'tier', 'Tier');
    const tier = normalizeTierItem(tierRaw ?? obj);
    const requiredRating = asNum(pick(obj, 'requiredRating', 'required_rating', 'RequiredRating'), tier.requiredRating);
    const ratingGap = Math.max(0, asNum(pick(obj, 'ratingGap', 'rating_gap', 'RatingGap'), 0));
    const ratingMet = asBool(pick(obj, 'ratingMet', 'rating_met', 'RatingMet'), ratingGap <= 0);
    const missingRankChartCount = Math.max(0, Math.round(asNum(pick(obj, 'missingRankChartCount', 'missing_rank_chart_count', 'MissingRankChartCount'), 0)));
    const sampleRaw = pick<unknown[]>(obj, 'sampleMissingCharts', 'sample_missing_charts', 'SampleMissingCharts') ?? [];
    const sampleMissingCharts = Array.isArray(sampleRaw) ? sampleRaw.map(normalizeMissingChart) : [];

    const targetOpPctRaw = pick(obj, 'targetOpPercent', 'target_op_percent', 'TargetOpPercent');
    const targetOpPercent = targetOpPctRaw == null ? (tier.requiredOpPercent ?? null) : asNum(targetOpPctRaw);
    const targetOpValRaw = pick(obj, 'targetOpValue', 'target_op_value', 'TargetOpValue');
    const targetOpValue = targetOpValRaw == null ? null : asNum(targetOpValRaw);
    const opNeeded = Math.max(0, asNum(pick(obj, 'opNeeded', 'op_needed', 'OpNeeded'), 0));
    const opMet = asBool(pick(obj, 'opMet', 'op_met', 'OpMet'), targetOpPercent == null || opNeeded <= 1e-9);

    return {
        tier,
        ratingMet,
        requiredRating,
        ratingGap,
        ratingAdvisory: asBool(pick(obj, 'ratingAdvisory', 'rating_advisory', 'RatingAdvisory', 'isRatingAdvisory', 'is_rating_advisory', 'IsRatingAdvisory'), tier.key === 'rainbow_extreme'),
        missingRankChartCount,
        sampleMissingCharts,
        targetOpPercent,
        targetOpValue,
        opNeeded,
        opMet,
        minAjcCharts: Math.max(0, Math.round(asNum(pick(obj, 'minAjcCharts', 'min_ajc_charts', 'MinAjcCharts'), 0))),
        maxAjcCharts: Math.max(0, Math.round(asNum(pick(obj, 'maxAjcCharts', 'max_ajc_charts', 'MaxAjcCharts'), 0))),
        canReachWithoutAjc: asBool(pick(obj, 'canReachWithoutAjc', 'can_reach_without_ajc', 'CanReachWithoutAjc'), true),
        minAjCharts: Math.max(0, Math.round(asNum(pick(obj, 'minAjCharts', 'min_aj_charts', 'MinAjCharts'), 0))),
        maxAjCharts: Math.max(0, Math.round(asNum(pick(obj, 'maxAjCharts', 'max_aj_charts', 'MaxAjCharts'), 0))),
    };
}

/**
 * Tolerantly normalizes WebContext `opHowTo` payload from camelCase, snake_case, or PascalCase.
 */
export function normalizeOpHowToData(raw: unknown): OpHowToData {
    const parsed = typeof raw === 'string' ? JSON.parse(raw) : raw;
    const obj = (parsed && typeof parsed === 'object' ? parsed : {}) as Record<string, unknown>;

    const currentOp = asNum(pick(obj, 'currentOp', 'current_op', 'CurrentOp'), 0);
    const maxOp = asNum(pick(obj, 'maxOp', 'max_op', 'MaxOp'), 0);
    const opPercentRaw = pick(obj, 'opPercent', 'op_percent', 'OpPercent');
    const opPercent = opPercentRaw != null ? asNum(opPercentRaw, 0) : (maxOp > 0 ? (currentOp / maxOp) * 100 : 0);

    const rcRaw = (pick<Record<string, unknown>>(obj, 'rankCounts', 'rank_counts', 'RankCounts') ?? {}) as Record<string, unknown>;
    const rankCounts: OpHowToRankCounts = {
        s: asNum(pick(rcRaw, 's', 'S', 'rankS', 'RankS'), 0),
        sp: asNum(pick(rcRaw, 'sp', 'Sp', 'sPlus', 'SPlus', 'rankSp', 'RankSp'), 0),
        ss: asNum(pick(rcRaw, 'ss', 'Ss', 'SS', 'rankSs', 'RankSs'), 0),
        ssp: asNum(pick(rcRaw, 'ssp', 'Ssp', 'ssPlus', 'SsPlus', 'rankSsp', 'RankSsp'), 0),
        sss: asNum(pick(rcRaw, 'sss', 'Sss', 'SSS', 'rankSss', 'RankSss'), 0),
        sssp: asNum(pick(rcRaw, 'sssp', 'Sssp', 'sssPlus', 'SssPlus', 'rankSssp', 'RankSssp'), 0),
        fc: pick(rcRaw, 'fc', 'Fc', 'FC') != null ? asNum(pick(rcRaw, 'fc', 'Fc', 'FC'), 0) : undefined,
        aj: asNum(pick(rcRaw, 'aj', 'Aj', 'AJ'), 0),
        ajc: asNum(pick(rcRaw, 'ajc', 'Ajc', 'AJC'), 0),
    };

    const achievedRaw = pick<unknown[]>(obj, 'achievedTiers', 'achieved_tiers', 'AchievedTiers') ?? [];
    const remainingRaw = pick<unknown[]>(obj, 'remainingUnachievedTiers', 'remaining_unachieved_tiers', 'RemainingUnachievedTiers') ?? [];

    return {
        nickname: String(pick(obj, 'nickname', 'Nickname', 'playerName', 'PlayerName') ?? 'CHUNITHM Player'),
        qq: pick<number | string>(obj, 'qq', 'Qq', 'QQ', 'userId', 'UserId') ?? null,
        avatarUrl: pick<string>(obj, 'avatarUrl', 'avatar_url', 'AvatarUrl') ?? null,
        dataSource: pick<string>(obj, 'dataSource', 'data_source', 'DataSource') ?? null,
        currentRating: asNum(pick(obj, 'currentRating', 'current_rating', 'CurrentRating', 'rating', 'Rating'), 0),
        currentOp,
        maxOp,
        opPercent,
        totalMuCharts: Math.max(0, Math.round(asNum(pick(obj, 'totalMuCharts', 'total_mu_charts', 'TotalMuCharts'), 0))),
        totalOpSongs: pick(obj, 'totalOpSongs', 'total_op_songs', 'TotalOpSongs', 'activeSongCount', 'active_song_count', 'ActiveSongCount') != null
            ? Math.max(0, Math.round(asNum(pick(obj, 'totalOpSongs', 'total_op_songs', 'TotalOpSongs', 'activeSongCount', 'active_song_count', 'ActiveSongCount'), 0)))
            : undefined,
        minRankAchieved: String(pick(obj, 'minRankAchieved', 'min_rank_achieved', 'MinRankAchieved') ?? '—'),
        rankCounts,
        achievedTiers: Array.isArray(achievedRaw) ? achievedRaw.map(normalizeTierItem) : [],
        nextTier: normalizeNextTier(pick(obj, 'nextTier', 'next_tier', 'NextTier')),
        remainingUnachievedTiers: Array.isArray(remainingRaw) ? remainingRaw.map(normalizeTierItem) : [],
    };
}
