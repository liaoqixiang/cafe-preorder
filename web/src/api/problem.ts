import { ERROR_CODES, type ErrorCode, type StaffOrder } from './types.ts';

/** The parts of an RFC 9457 Problem Details body this client uses. */
export interface Problem {
  code: ErrorCode | 'unknown';
  status: number;
  title: string;
  detail?: string;
  correlationId?: string;
  /** validation_failed: field name to messages. */
  errors?: Record<string, string[]>;
  /** stale_version: the order as it is now. */
  order?: StaffOrder;
  /** item_unavailable: the ids of the items that are not available. */
  items?: string[];
}

/**
 * Thrown by the API client. `kind: 'network'` means no response arrived (dropped connection, offline,
 * aborted): the request may or may not have reached the server. `kind: 'http'` carries a parsed problem.
 */
export class ApiError extends Error {
  readonly kind: 'network' | 'http';
  readonly problem: Problem;
  readonly retryAfterSeconds: number | undefined;

  constructor(kind: 'network' | 'http', problem: Problem, retryAfterSeconds?: number) {
    super(problem.title);
    this.name = 'ApiError';
    this.kind = kind;
    this.problem = problem;
    this.retryAfterSeconds = retryAfterSeconds;
  }

  get code(): Problem['code'] {
    return this.problem.code;
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isErrorCode(value: unknown): value is ErrorCode {
  return typeof value === 'string' && (ERROR_CODES as readonly string[]).includes(value);
}

function isStaffOrder(value: unknown): value is StaffOrder {
  return (
    isRecord(value) &&
    typeof value.id === 'string' &&
    typeof value.code === 'string' &&
    typeof value.status === 'string' &&
    typeof value.version === 'number' &&
    typeof value.slotStartUtc === 'string'
  );
}

/** Turns any error body (or none) into a Problem. Unknown or missing codes become 'unknown'. */
export function parseProblem(status: number, body: unknown): Problem {
  const problem: Problem = { code: 'unknown', status, title: 'Something went wrong.' };
  if (!isRecord(body)) return problem;
  if (isErrorCode(body.code)) problem.code = body.code;
  if (typeof body.title === 'string') problem.title = body.title;
  if (typeof body.detail === 'string') problem.detail = body.detail;
  if (typeof body.correlationId === 'string') problem.correlationId = body.correlationId;
  if (isRecord(body.errors)) {
    const errors: Record<string, string[]> = {};
    for (const [field, messages] of Object.entries(body.errors)) {
      if (Array.isArray(messages)) errors[field] = messages.filter((m): m is string => typeof m === 'string');
    }
    problem.errors = errors;
  }
  if (isStaffOrder(body.order)) problem.order = body.order;
  if (Array.isArray(body.items)) problem.items = body.items.filter((i): i is string => typeof i === 'string');
  return problem;
}

export function parseRetryAfter(header: string | null): number | undefined {
  if (header === null) return undefined;
  const seconds = Number.parseInt(header, 10);
  return Number.isFinite(seconds) && seconds >= 0 ? seconds : undefined;
}
