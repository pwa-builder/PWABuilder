import { LitElement, css, html, nothing } from 'lit';
import type { PropertyValues, TemplateResult } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import '@awesome.me/webawesome/dist/components/button/button.js';
import type { AdminClient } from './admin-client.ts';

const metrics = { visit: 'Visitors', ios: 'iOS packagers', googlePlay: 'Google Play packagers', microsoftStore: 'Microsoft Store packagers' } as const;
const ranges = { day: 'Day', week: 'Week', month: 'Month', '12months': '12 months', '24months': '24 months' } as const;
type Metric = keyof typeof metrics;
type Range = keyof typeof ranges;
interface Period {
  id: Range;
  startDay: string;
  endDay: string;
  counts: Record<Metric, number | null>;
}
interface Statistics {
  generatedAt: string;
  collectionStarted: Record<Metric, string | null>;
  periods: Period[];
}

function fields(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value)) {
    throw new Error('Invalid statistics.');
  }
  return value as Record<string, unknown>;
}

function day(value: unknown): string {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(value) ||
    !Number.isFinite(Date.parse(value)) || new Date(value).toISOString().slice(0, 10) !== value) {
    throw new Error('Invalid statistics date.');
  }
  return value;
}

function parseStatistics(value: unknown): Statistics {
  const data = fields(value);
  const coverage = fields(data.collectionStarted);
  const collectionStarted = {} as Record<Metric, string | null>;
  for (const metric of Object.keys(metrics) as Metric[]) {
    collectionStarted[metric] = coverage[metric] === null ? null : day(coverage[metric]);
  }
  if (!Array.isArray(data.periods) || data.periods.length !== 5 ||
    typeof data.generatedAt !== 'string' || !Number.isFinite(Date.parse(data.generatedAt))) {
    throw new Error('Invalid statistics snapshot.');
  }
  const periods = data.periods.map((value: unknown): Period => {
    const period = fields(value);
    if (typeof period.id !== 'string' || !Object.hasOwn(ranges, period.id)) {
      throw new Error('Invalid statistics range.');
    }
    const counts = fields(period.counts);
    const safeCounts = {} as Record<Metric, number | null>;
    for (const metric of Object.keys(metrics) as Metric[]) {
      const count = counts[metric];
      if (count !== null && (typeof count !== 'number' || !Number.isSafeInteger(count) || count < 0)) {
        throw new Error('Invalid statistics count.');
      }
      safeCounts[metric] = count as number | null;
    }
    return { id: period.id as Range, startDay: day(period.startDay), endDay: day(period.endDay), counts: safeCounts };
  });
  if (new Set(periods.map(period => period.id)).size !== 5 ||
    periods.some(period => period.startDay >= period.endDay)) {
    throw new Error('Invalid statistics windows.');
  }
  return { generatedAt: data.generatedAt, collectionStarted, periods };
}

@customElement('usage-statistics')
export class UsageStatisticsPanel extends LitElement {
  @property({ attribute: false }) client?: AdminClient;
  @state() private data?: Statistics;
  @state() private selected: Range = 'day';
  @state() private loading = true;
  @state() private error = false;
  private request?: AbortController;

  static styles = css`
    :host { display: block; margin-block: 1.5rem 2rem; }
    .toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: .75rem; }
    select { font: inherit; padding: .5rem; border: 1px solid #777; border-radius: .25rem; }
    .table-wrapper { overflow: auto; max-inline-size: 100%; }
    table { border-collapse: separate; border-spacing: 0; inline-size: 100%; margin-block: 1rem; text-align: start; }
    caption { font-weight: bold; text-align: start; margin-block: .5rem; }
    th, td { padding: .75rem; border-block-end: 1px solid #ccc; vertical-align: top; }
    th { text-align: start; }
    thead th { position: sticky; inset-block-start: 0; background: white; }
    tbody th { position: sticky; inset-inline-start: 0; background: white; }
    .count { font-size: 1.4rem; font-variant-numeric: tabular-nums; }
    small { display: block; }
  `;

  protected updated(changed: PropertyValues<this>): void {
    if (changed.has('client') && this.client) {
      void this.load();
    }
  }

  disconnectedCallback(): void {
    this.request?.abort();
    this.data = undefined;
    super.disconnectedCallback();
  }

  private async load(): Promise<void> {
    this.request?.abort();
    const request = new AbortController();
    this.request = request;
    this.loading = true;
    this.error = false;
    this.data = undefined;
    try {
      const data = parseStatistics(await this.client?.getStatistics(request.signal));
      if (!request.signal.aborted) {
        this.data = data;
      }
    } catch {
      if (!request.signal.aborted) {
        this.error = true;
      }
    } finally {
      if (!request.signal.aborted) {
        this.loading = false;
      }
    }
  }

  render(): TemplateResult {
    const data = this.data;
    const period = data?.periods.find(item => item.id === this.selected);
    return html`<section aria-labelledby="usage-heading" aria-busy=${this.loading}>
      <h2 id="usage-heading">Usage statistics</h2>
      <p>Unique browsers, not people. Packaging counts successful generation, not store publication.
        Each browser counts once per range and can appear under multiple stores.</p>
      <div class="toolbar">
        <label for="usage-range">Time range</label>
        <select id="usage-range" .value=${this.selected} @change=${(event: Event): void => {
          this.selected = (event.target as HTMLSelectElement).value as Range;
        }}>
          ${Object.entries(ranges).map(([id, label]) => html`<option value=${id}>${label}</option>`)}
        </select>
        <wa-button ?disabled=${this.loading} @click=${this.load}>Refresh statistics</wa-button>
      </div>
      ${this.loading ? html`<p>Loading usage statistics...</p>` : nothing}
      ${this.error ? html`<p role="alert">Usage statistics are unavailable. Refresh statistics or sign in again.</p>` : nothing}
      ${data && period ? html`
        <p>UTC dates: ${period.startDay} to ${period.endDay} (end exclusive).
          Week = 7 days; month = 30 days; longer ranges = calendar months. Includes today.</p>
        <div class="table-wrapper" tabindex="0" role="region" aria-label="Usage counts">
          <table>
            <caption>${ranges[this.selected]} usage</caption>
            <thead><tr><th scope="col">Metric</th><th scope="col">Unique browsers</th><th scope="col">History</th></tr></thead>
            <tbody>${(Object.keys(metrics) as Metric[]).map(metric => {
              const start = data.collectionStarted[metric];
              const count = period.counts[metric];
              return html`<tr>
                <th scope="row">${metrics[metric]}</th>
                <td class="count">${count === null ? 'Not available' : count.toLocaleString()}</td>
                <td>${start ? html`${start < period.startDay ? 'Collected since' : 'Incomplete history; collected since'} ${start}`
                  : 'Collection has not started'}</td>
              </tr>`;
            })}</tbody>
          </table>
        </div>
        <small>Snapshot: ${new Date(data.generatedAt).toUTCString()}. Cached for up to 5 minutes.
          Uncollected history cannot be reconstructed. Browser storage restrictions and telemetry failures can undercount;
          clearing storage or changing devices can count someone again.</small>
      ` : nothing}
    </section>`;
  }
}
