export interface Score {
    ds: number;
    fc: string;
    full_chain?: string;
    clear?: string | null;
    level: string;
    level_index: number;
    level_label: string;
    mid: number;
    ra: number;
    score: number;
    title: string;
    Rank?: string;
    rank?: string;
}

export interface ChuOpSummary {
    current_op: number;
    max_op: number;
    op_percent: number;
    current_tier?: string | null;
    next_tier?: string | null;
    next_tier_op_percent?: number | null;
    op_to_next_tier?: number | null;
    missing_rank_charts?: number | null;
    next_tier_min_rank?: string | null;
}

export interface ChuRatingRecords {
    b30?: Score[];
    best?: Score[];
    r10?: Score[];
    n20?: Score[];
}

export interface ChuRatingPayload {
    IsB50?: boolean;
    is_b50?: boolean;
    DataSource?: string;
    data_source?: string;
    rating: number;
    records: ChuRatingRecords;
    nickname: string;
    title?: string | null;
    filtered_title?: string | null;
    merged?: boolean;
    qq?: number | string | null;
    avatarUrl?: string | null;
    avatar_url?: string | null;
    op_summary?: ChuOpSummary | null;
}

/**
 * Normalizes optional op_summary from either snake_case (canonical) or camelCase/PascalCase.
 */
export function normalizeOpSummary(raw: unknown): ChuOpSummary | null {
    if (!raw || typeof raw !== 'object') return null;
    const obj = raw as Record<string, unknown>;
    const currentOp = Number(obj.current_op ?? obj.currentOp ?? obj.CurrentOp);
    const maxOp = Number(obj.max_op ?? obj.maxOp ?? obj.MaxOp);
    if (!Number.isFinite(currentOp) || !Number.isFinite(maxOp) || maxOp <= 0) return null;

    const rawPercent = Number(obj.op_percent ?? obj.opPercent ?? obj.OpPercent);
    const opPercent = Number.isFinite(rawPercent) ? rawPercent : (currentOp / maxOp) * 100;

    const rawOpGap = obj.op_to_next_tier ?? obj.opToNextTier ?? obj.OpToNextTier;
    const opToNextTier = rawOpGap == null ? null : Number(rawOpGap);

    const rawMissing = obj.missing_rank_charts ?? obj.missingRankCharts ?? obj.MissingRankCharts ?? obj.missingRankChartsToNextTier ?? obj.MissingRankChartsToNextTier;
    const missingRankCharts = rawMissing == null ? null : Number(rawMissing);

    const rawNextPct = obj.next_tier_op_percent ?? obj.nextTierOpPercent ?? obj.NextTierOpPercent;
    const nextTierOpPercent = rawNextPct == null ? null : Number(rawNextPct);

    const pickTierName = (...keys: string[]): string | null => {
        for (const k of keys) {
            const v = obj[k];
            if (typeof v === 'string' && v.trim().length > 0) return v.trim();
            if (v && typeof v === 'object') {
                const t = v as Record<string, unknown>;
                const n = t.name ?? t.Name ?? t.shortName ?? t.ShortName ?? t.shortBadge ?? t.ShortBadge;
                if (typeof n === 'string' && n.trim().length > 0) return n.trim();
            }
        }
        return null;
    };

    return {
        current_op: currentOp,
        max_op: maxOp,
        op_percent: opPercent,
        current_tier: pickTierName('current_tier', 'currentTier', 'CurrentTier'),
        next_tier: pickTierName('next_tier', 'nextTier', 'NextTier'),
        next_tier_op_percent: nextTierOpPercent != null && Number.isFinite(nextTierOpPercent) ? nextTierOpPercent : null,
        op_to_next_tier: opToNextTier != null && Number.isFinite(opToNextTier) ? Math.max(0, opToNextTier) : null,
        missing_rank_charts: missingRankCharts != null && Number.isFinite(missingRankCharts) ? Math.max(0, Math.round(missingRankCharts)) : null,
        next_tier_min_rank: pickTierName('next_tier_min_rank', 'nextTierMinRank', 'NextTierMinRank'),
    };
}

/**
 * Safely computes average rating over actual non-empty entries (0 when empty; never divides by hardcoded 30/20).
 */
export function computeSafeAverageRa(entries: readonly (Score | null | undefined)[] | null | undefined): number {
    if (!Array.isArray(entries) || entries.length === 0) return 0;
    let sum = 0;
    let count = 0;
    for (const entry of entries) {
        if (!entry) continue;
        const ra = Number(entry.ra);
        if (Number.isFinite(ra)) {
            sum += ra;
            count += 1;
        }
    }
    return count === 0 ? 0 : sum / Math.max(1, count);
}

/**
 * Resolves CHUNITHM possession tier visual key from Chinese/Japanese/English tier labels.
 */
export function resolvePossessionTierKey(label?: string | null): 'rainbow_extreme' | 'rainbow' | 'platinum' | 'gold' | 'silver' | 'none' {
    if (!label) return 'none';
    const text = label.trim().toLowerCase();
    if (!text) return 'none';
    if (text.includes('极') || text.includes('極') || text.includes('extreme')) return 'rainbow_extreme';
    if (text.includes('虹') || text.includes('彩') || text.includes('rainbow')) return 'rainbow';
    if (text.includes('铂') || text.includes('鉑') || text.includes('白金') || text.includes('platinum')) return 'platinum';
    if (text.includes('金') || text.includes('gold')) return 'gold';
    if (text.includes('银') || text.includes('銀') || text.includes('silver')) return 'silver';
    return 'none';
}
