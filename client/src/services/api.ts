// Service layer — the ONLY place in the app that talks to the backend.
// With VITE_API_URL unset, deterministic mock data is used.
// For local API mode set VITE_API_URL=/api; vite.config.ts proxies it to :8080.
//
// API contracts are based on Darowiin/ProPhoneService feat/backend-foundation:
//   GET /api/orders?page=N, POST /api/orders, PATCH /api/orders/{id}/status
//   GET /api/services
// Order creation sends name, contact, device, visit time and the selected
// service ids; the API computes the total price from those ids.

import { accountMock, serviceMeta, workshop } from '../mocks/db.ts';
import { refresh as authServiceRefresh } from './auth.ts';
import { bearerToken, dropSession, installRefreshed } from '../lib/auth/session.svelte.ts';
import type { AuthSession } from './auth.ts';

export type RepairStatus =
	| 'PendingContact'
	| 'Created'
	| 'InProgress'
	| 'Ready'
	| 'Completed'
	| 'Cancelled';

export interface RepairOrderDto {
	id: string;
	/** Human-readable order number (З-000001); the Guid `id` stays for routes. */
	orderNumber: string;
	clientName: string | null;
	deviceName: string;
	serviceName: string | null;
	price: number | null;
	priceFrom: boolean;
	/** Описание проблемы со слов клиента (V3). */
	problem: string | null;
	status: RepairStatus | null;
	createdAt: string;
	preferredVisitAt: string | null;
	statusTimeline?: RepairStatusHistoryDto[];
}

export interface RepairStatusHistoryDto {
	status: RepairStatus;
	/** Русское название статуса от API (RepairStatusNames). */
	statusName: string;
	changedAt: string;
	/** Осталось в домене, но в пользовательском сценарии не используется. */
	comment: string | null;
}

export interface ServiceDto {
	id: string;
	name: string;
	price: number;
	description: string | null;
	/** Sprint 2: master price management hides a service instead of deleting it. */
	isActive: boolean;
}

/**
 * Mirrors POST /api/orders (sprint 3): phone is the only contact, VK is the
 * only confirmation and notification channel.
 */
export interface CreateOrderPayload {
	name: string;
	phone: string | null;
	deviceType: 'Phone' | 'Tablet' | 'Laptop';
	deviceManufacturer: string;
	deviceModel: string;
	preferredVisitAt: string;
	serviceIds: string[];
	/** Описание проблемы со слов клиента (V3). */
	problemDescription: string | null;
}

export interface MessengerLinkDto {
	channel: 'Vk';
	url: string;
	expiresAtUtc: string;
}

export interface CreateOrderResult {
	id: string;
	/** Постоянный номер заявки (З-000001) для интерфейса и уведомлений. */
	orderNumber: string;
	/** True — заявка PendingContact: подтвердите телефон кодом из VK. */
	requiresContactConfirmation: boolean;
	/** Ссылка на диалог сообщества VK с одноразовым токеном привязки. */
	messengerLink: MessengerLinkDto | null;
	status: RepairStatus | null;
}

export class ApiError extends Error {
	constructor(
		message: string,
		readonly status?: number,
		readonly fieldErrors: Record<string, string[]> = {}
	) {
		super(message);
		this.name = 'ApiError';
	}
}

// ─── Status transitions (mirrors RepairStatusTransitions from Domain.Shared) ──

export const statusTransitions: Record<RepairStatus, RepairStatus[]> = {
	PendingContact: ['Created', 'Cancelled'],
	Created: ['InProgress', 'Ready', 'Cancelled'],
	InProgress: ['Ready', 'Cancelled'],
	Ready: ['Completed'],
	Completed: [],
	Cancelled: []
};

/** Mirrors RepairStatusNames from Domain.Shared — the API sends `statusName`,
 *  these labels keep the mock mode and fallbacks in sync. */
export const statusLabels: Record<RepairStatus, string> = {
	PendingContact: 'Ожидает подтверждения',
	Created: 'Заявка принята',
	InProgress: 'В ремонте',
	Ready: 'Готов к выдаче',
	Completed: 'Выдан клиенту',
	Cancelled: 'Заявка отменена'
};

const mockServices: ServiceDto[] = [
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e01', name: 'Диагностика (выявление неисправности)', price: 0, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e02', name: 'Замена дисплейного модуля', price: 1500, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e03', name: 'Замена разъема зарядки', price: 1200, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e04', name: 'Замена аккумулятора', price: 1500, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e05', name: 'Замена микрофона', price: 1500, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e06', name: 'Замена динамика', price: 1100, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e07', name: 'Замена кнопки', price: 1200, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e08', name: 'Замена камеры', price: 1500, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e09', name: 'Профилактика', price: 1000, description: null, isActive: true },
	{ id: '6f0d2a71-3f2e-4b1e-9d1f-0a1b2c3d4e10', name: 'Чистка сеток и разъемов', price: 700, description: null, isActive: true }
];

// ─── Mock store (module-level, so changes persist during the session) ───────

const orders: RepairOrderDto[] = [
	{
		id: 'a1f3c2d4-0001-4a01-9c11-111111111111',
		orderNumber: 'З-1048',
		clientName: 'Анна Смирнова',
		deviceName: 'iPhone 13',
		serviceName: 'Замена аккумулятора',
		price: 3490,
		priceFrom: false,
		problem: null,
		status: 'InProgress',
		createdAt: '2026-10-01T10:24:00Z',
		preferredVisitAt: '2026-10-01T11:00:00Z'
	},
	{
		id: 'a1f3c2d4-0002-4a01-9c11-222222222222',
		orderNumber: 'З-1047',
		clientName: 'Дмитрий Волков',
		deviceName: 'Samsung Galaxy S23',
		serviceName: 'Замена дисплея',
		price: 9900,
		priceFrom: true,
		problem: null,
		status: 'InProgress',
		createdAt: '2026-10-01T09:10:00Z',
		preferredVisitAt: null
	},
	{
		id: 'a1f3c2d4-0003-4a01-9c11-333333333333',
		orderNumber: 'З-1046',
		clientName: 'Мария Соколова',
		deviceName: 'Xiaomi Redmi Note 12',
		serviceName: 'Не заряжается',
		price: 2490,
		priceFrom: true,
		problem: null,
		status: 'Created',
		createdAt: '2026-10-01T08:45:00Z',
		preferredVisitAt: '2026-10-01T15:00:00Z'
	},
	{
		id: 'a1f3c2d4-0004-4a01-9c11-444444444444',
		orderNumber: 'З-1045',
		clientName: 'Илья Козлов',
		deviceName: 'iPhone 14',
		serviceName: 'Замена заднего стекла',
		price: 5900,
		priceFrom: false,
		problem: null,
		status: 'InProgress',
		createdAt: '2026-09-30T16:20:00Z',
		preferredVisitAt: null
	},
	{
		id: 'a1f3c2d4-0005-4a01-9c11-555555555555',
		orderNumber: 'З-1021',
		clientName: 'Анна Смирнова',
		deviceName: 'iPhone 13',
		serviceName: 'Замена дисплея',
		price: 9900,
		priceFrom: false,
		problem: null,
		status: 'Completed',
		createdAt: '2026-08-12T14:05:00Z',
		preferredVisitAt: null
	},
	{
		id: 'a1f3c2d4-0006-4a01-9c11-666666666666',
		orderNumber: 'З-0986',
		clientName: 'Анна Смирнова',
		deviceName: 'Samsung Galaxy A52',
		serviceName: 'Замена разъёма зарядки',
		price: 2490,
		priceFrom: false,
		problem: null,
		status: 'Completed',
		createdAt: '2026-05-24T12:00:00Z',
		preferredVisitAt: null
	},
	{
		id: 'a1f3c2d4-0007-4a01-9c11-777777777777',
		orderNumber: 'З-0912',
		clientName: 'Анна Смирнова',
		deviceName: 'iPhone 11',
		serviceName: 'Замена аккумулятора',
		price: 2990,
		priceFrom: false,
		problem: null,
		status: 'Completed',
		createdAt: '2026-02-03T10:30:00Z',
		preferredVisitAt: null
	}
];

// Master panel stats derived from the loaded orders. The current backend DTO
// returns no revenue or client fields, so those cards render placeholders live.

export interface MasterStats {
	todayCount: number;
	todayDelta: string;
	inWork: number;
	inWorkNote: string;
	revenueMonth: string | null;
	revenueNote: string;
	clientsCount: number | null;
	clientsNote: string;
	totalOrders: number;
	statusCounts: Record<RepairStatus, number>;
}

const priceFormat = new Intl.NumberFormat('ru-RU');

export function deriveMasterStats(
	source: RepairOrderDto[],
	backendMode = false,
	now = new Date()
): MasterStats {
	const statusCounts: Record<RepairStatus, number> = {
		PendingContact: 0,
		Created: 0,
		InProgress: 0,
		Ready: 0,
		Completed: 0,
		Cancelled: 0
	};
	let todayCount = 0;
	let yesterdayCount = 0;
	let inWork = 0;
	const clients = new Set<string>();
	const nowMonth = now.getUTCMonth();
	const nowYear = now.getUTCFullYear();
	const monthStart = Date.UTC(nowYear, nowMonth, 1);
	let monthRevenue = 0;
	let monthCompleted = 0;

	for (const order of source) {
		if (order.status) statusCounts[order.status]++;
		if (order.clientName) clients.add(order.clientName);
		const created = new Date(order.createdAt);
		if (sameWorkshopDay(created, now)) todayCount++;
		if (sameWorkshopDay(created, new Date(now.getTime() - 86_400_000))) yesterdayCount++;
		if (order.status === 'InProgress') inWork++;
		// API mode warms the price for every loaded row (detail enrichment),
		// so the month revenue is computable locally — but only over the
		// loaded page, hence the honest note for the backend mode.
		if (order.status === 'Completed' && order.price !== null && created.getTime() >= monthStart) {
			monthRevenue += order.price;
			monthCompleted++;
		}
	}

	const monthName = now.toLocaleDateString('ru-RU', { month: 'long', timeZone: workshop.timeZone });
	const delta = todayCount - yesterdayCount;
	return {
		todayCount,
		todayDelta:
			delta === 0
				? 'как вчера'
				: `${delta > 0 ? '+' : ''}${delta} к предыдущему дню`,
		inWork,
		inWorkNote: 'На мастере с момента приёма',
		revenueMonth: `${priceFormat.format(monthRevenue)} ₽`,
		revenueNote: backendMode
			? `по загруженным заявкам · ${monthCompleted} ${pluralize(monthCompleted, ['ремонт', 'ремонта', 'ремонтов'])}`
			: `${monthName} ${now.getUTCFullYear()} · ${monthCompleted} ${pluralize(monthCompleted, ['ремонт', 'ремонта', 'ремонтов'])}`,
		clientsCount: clients.size,
		clientsNote: backendMode ? 'уникальные клиенты в выборке' : 'Клиенты в мок-данных',
		totalOrders: source.length,
		statusCounts
	};
}

function sameWorkshopDay(a: Date, b: Date): boolean {
	const format = new Intl.DateTimeFormat('en-CA', {
		timeZone: workshop.timeZone,
		year: 'numeric',
		month: '2-digit',
		day: '2-digit'
	});

	return format.format(a) === format.format(b);
}

function pluralize(n: number, forms: [string, string, string]): string {
	const mod10 = n % 10;
	const mod100 = n % 100;
	if (mod10 === 1 && mod100 !== 11) return forms[0];
	if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return forms[1];
	return forms[2];
}

let nextOrderNumber = 1049;

// Set VITE_API_URL=/api to use the backend. Vite proxies /api to localhost:8080.
const apiBase = (import.meta.env.VITE_API_URL ?? '').replace(/\/$/, '');
export const isMockMode = apiBase.length === 0;
const apiPageSize = 25; // OrderWorkflowService.PageSize in feat/backend-foundation

interface BackendOrderDto {
	id: string;
	/** Постоянный номер заявки (З-000001). */
	orderNumber: string;
	status: RepairStatus | null;
	/** Русское название статуса от API (RepairStatusNames). */
	statusName: string;
	device: { type: string; manufacturer: string; model: string };
	preferredVisitAt: string | null;
	createdAt: string;
	statusTimeline: RepairStatusHistoryDto[];
}

/** GET /orders/{id} or GET /me/orders/{id} — the list DTO omits these fields. */
interface BackendOrderDetailDto extends BackendOrderDto {
	client: { id: string; name: string; phone: string | null } | null;
	/** Контакты из формы заявки: клиент ещё не создан, пока заявка не подтверждена. */
	contactName: string | null;
	contactPhone: string | null;
	services: { serviceId: string; name: string; price: number }[];
	totalPrice: number;
	problemDescription: string | null;
}

interface BackendCreateOrderResponse {
	id: string;
	orderNumber: string;
	requiresContactConfirmation: boolean;
	messengerLink: { channel: string; url: string; expiresAtUtc: string } | null;
}

function asFrontendOrder(order: BackendOrderDto): RepairOrderDto {
	return {
		id: order.id,
		orderNumber: order.orderNumber,
		clientName: null,
		deviceName: [order.device.manufacturer, order.device.model].filter(Boolean).join(' '),
		serviceName: null,
		price: null,
		priceFrom: false,
		problem: null,
		status: order.status,
		createdAt: order.createdAt,
		preferredVisitAt: order.preferredVisitAt,
		statusTimeline: order.statusTimeline
	};
}

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
	const send = async (): Promise<Response> => {
		const headers = new Headers(init?.headers);
		if (init?.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
		const token = bearerToken();
		if (token) headers.set('Authorization', `Bearer ${token}`);
		return fetch(`${apiBase}${path}`, { ...init, headers });
	};

	let response = await send();

	// Access token lives ~15 minutes: on 401 exchange the refresh cookie once
	// and replay the request; a second 401 propagates to the caller.
	// Auth endpoints must never trigger the refresh themselves — that would
	// recurse into /auth/refresh and hang on its own pending promise.
	const isAuthEndpoint = path.startsWith('/auth/');
	if (response.status === 401 && !isAuthEndpoint) {
		const refreshed = await authRefresh();
		if (refreshed) {
			// Install the new token into the reactive session, otherwise the
			// replay still carries the expired bearer and fails with 401.
			installRefreshed(refreshed);
			response = await send();
		}
	}

	if (!response.ok) {
		// The refresh cookie no longer works: nothing will recover the
		// session server-side, so drop the stored identity.
		if (response.status === 401) dropSession();
		let message = `API вернул ${response.status}`;
		let fieldErrors: Record<string, string[]> = {};
		try {
			const body = (await response.json()) as {
				title?: string;
				detail?: string;
				errors?: Record<string, string[]>;
			};
			fieldErrors = body.errors ?? {};
			message = Object.values(fieldErrors).flat()[0] ?? body.detail ?? body.title ?? message;
		} catch {
			// Some API errors, including 204 responses, have no JSON body.
		}
		throw new ApiError(message, response.status, fieldErrors);
	}
	if (response.status === 204) return undefined as T;
	return (await response.json()) as T;
}

/**
 * Exchanges the HttpOnly refresh cookie for a fresh access token.
 * Returns the new session, or null when the cookie no longer works.
 */
let refreshInFlight: Promise<AuthSession | null> | null = null;

function authRefresh(): Promise<AuthSession | null> {
	refreshInFlight ??= (async () => {
		const refreshed = await authServiceRefresh();
		if (refreshed) return refreshed;
		dropSession();
		return null;
	})().finally(() => {
		refreshInFlight = null;
	});
	return refreshInFlight;
}

const delay = (ms = 250) => {
	const { promise, resolve } = Promise.withResolvers<void>();
	setTimeout(resolve, ms);
	return promise;
};

/** Sprint-2 card 7: filter by the preferred visit date (ISO yyyy-mm-dd). */
interface FetchOrdersOptions {
	from?: string;
	to?: string;
}

export async function fetchOrders(options: FetchOrdersOptions = {}): Promise<RepairOrderDto[]> {
	if (isMockMode) {
		await delay();
		return [...orders];
	}

	const params = new URLSearchParams();
	if (options.from) params.set('visitFrom', `${options.from}T00:00:00Z`);
	if (options.to) params.set('visitTo', `${options.to}T23:59:59Z`);
	const suffix = params.size > 0 ? `&${params.toString()}` : '';

	const result: RepairOrderDto[] = [];
	for (let page = 1; ; page++) {
		const items = await request<BackendOrderDto[]>(`/orders?page=${page}${suffix}`);
		result.push(...items.map(asFrontendOrder));
		if (items.length < apiPageSize) break;
	}

	// The list DTO carries no client/problem/price; the detail endpoint does.
	// Детали догружаются дозированно: nginx держит отдельную очередь
	// (api_details, 30/мин, burst 25 без nodelay), поэтому параллельный
	// прогрев не выжигает квоту создания и не ловит 429.
	await Promise.all(
		result.map(async (order, index) => {
			// мягкая волна: следующая пачка деталей стартует с разницей,
			// чтобы попасть в средний темп очереди
			await delay(200 * (index % 8));
			try {
				const detail = await request<BackendOrderDetailDto>(`/orders/${order.id}`);
				order.clientName = detail.client?.name ?? detail.contactName ?? null;
				order.problem = detail.problemDescription ?? null;
				order.price = Number(detail.totalPrice);
				order.priceFrom = false;
				order.serviceName = detail.services?.map((service) => service.name).join(', ') || null;
			} catch {
				// leave the row as-is
			}
		})
	);
	return result;
}

// Sprint-2 price CRUD (cards 8–9) is live on the backend: writes go straight
// to the API; the hidden service disappears from the public list via the
// cache invalidation on the backend.

export interface ServiceInput {
	name: string;
	price: number;
	description: string | null;
}

export async function createService(input: ServiceInput): Promise<ServiceDto> {
	if (isMockMode) return mockCreateService(input);
	return asService(await request<Record<string, unknown>>('/services', { method: 'POST', body: JSON.stringify(input) }));
}

async function mockCreateService(input: ServiceInput): Promise<ServiceDto> {
	await delay(300);
	const created: ServiceDto = { id: `local-${crypto.randomUUID()}`, isActive: true, ...input };
	mockServices.push(created);
	return { ...created };
}

export async function updateService(id: string, input: ServiceInput): Promise<void> {
	if (isMockMode) return mockUpdateService(id, input);
	await request<void>(`/services/${encodeURIComponent(id)}`, { method: 'PUT', body: JSON.stringify(input) });
}

async function mockUpdateService(id: string, input: ServiceInput): Promise<void> {
	await delay(300);
	const local = mockServices.find((item) => item.id === id);
	if (!local) throw new ApiError('Услуга не найдена', 404);
	local.name = input.name;
	local.price = input.price;
	local.description = input.description;
}

/** Sprint-2 card 8: hiding, not deleting (is_active=false). */
export async function hideService(id: string): Promise<void> {
	if (isMockMode) return mockHideService(id);
	await request<void>(`/services/${encodeURIComponent(id)}`, { method: 'DELETE' });
}

async function mockHideService(id: string): Promise<void> {
	await delay(300);
	const local = mockServices.find((item) => item.id === id);
	if (!local) throw new ApiError('Услуга не найдена', 404);
	local.isActive = false;
}

export function asService(raw: Record<string, unknown>): ServiceDto {
	return {
		id: String(raw['id'] ?? ''),
		name: String(raw['name'] ?? ''),
		price: Number(raw['price'] ?? 0),
		description: (raw['description'] as string | null) ?? null,
		isActive: true
	};
}

// ─── Sprint 2: master statistics dashboard (card 10/17) ─────────────────────

export type StatsPeriod = 'month' | 'quarter' | 'all';

export interface MasterStatsDto {
	/** Completed repairs grouped by device type, e.g. «Phone» → 12. */
	repairsByType: Record<string, number>;
	/** Total price of completed orders in the period. */
	completedSum: number;
	/** Number of completed orders in the period. */
	completedCount: number;
}

export interface MasterClientsPage {
	items: {
		id: string;
		name: string;
		phone: string | null;
		orderCount: number;
		lastOrderAt: string | null;
	}[];
	total: number;
	pageSize: number;
}

export async function fetchMasterClients(search: string, page: number, signal: AbortSignal): Promise<MasterClientsPage> {
	if (isMockMode) {
		const { user, orders } = accountMock;
		const digits = search.replace(/\D/g, '').replace(/^8(?=\d{10}$)/, '7');
		const matches = user.name.toLowerCase().includes(search.toLowerCase())
			|| (digits && user.phone.replace(/\D/g, '').includes(digits));
		const items = matches && page === 1
			? [{ ...user, orderCount: orders.length, lastOrderAt: orders[0]?.createdAt ?? null }]
			: [];
		return { items, total: matches ? 1 : 0, pageSize: apiPageSize };
	}

	const params = new URLSearchParams({ page: String(page) });
	if (search) params.set('search', search);
	return request('/master/clients?' + params, { signal });
}

export async function fetchMasterStats(period: StatsPeriod): Promise<MasterStatsDto> {
	if (isMockMode) return mockMasterStats(period);
	try {
		const raw = await request<{
			fromUtc: string | null;
			toUtc: string | null;
			completedTotalPrice: number;
			completedByDeviceType: { type: string; count: number }[];
		}>(`/master/stats?period=${period.charAt(0).toUpperCase()}${period.slice(1)}`);

		return {
			repairsByType: Object.fromEntries(
				raw.completedByDeviceType.map((item) => [item.type, item.count])
			),
			completedSum: Number(raw.completedTotalPrice),
			completedCount: raw.completedByDeviceType.reduce((sum, item) => sum + item.count, 0)
		};
	} catch (error) {
		if (error instanceof ApiError && (error.status === 404 || error.status === 405)) return mockMasterStats(period);
		throw error;
	}
}

/** Demo data in the mockup's spirit: October 2026, mixed device types. */
async function mockMasterStats(period: StatsPeriod): Promise<MasterStatsDto> {
	await delay(250);
	const all = {
		Phone: 14,
		Tablet: 4,
		Laptop: 2
	};
	const month = { Phone: 6, Tablet: 2, Laptop: 1 };
	const quarter = { Phone: 11, Tablet: 3, Laptop: 2 };
	if (period === 'month') return { repairsByType: month, completedSum: 24890, completedCount: 9 };
	if (period === 'quarter') return { repairsByType: quarter, completedSum: 84340, completedCount: 16 };
	return { repairsByType: all, completedSum: 129800, completedCount: 20 };
}

// ─── Public price + order flow (cards 3, 7, 8) ──────────────────────────────

export async function fetchMyProfile(): Promise<{ name: string; phone: string | null }> {
	if (isMockMode) return accountMock.user;
	return request('/me');
}

export async function fetchServices(): Promise<ServiceDto[]> {
	if (isMockMode) return mockServices.filter((service) => service.isActive);
	return (await request<Record<string, unknown>[]>('/services')).map(asService);
}

export async function fetchMasterServices(): Promise<ServiceDto[]> {
	// Same public list: the backend returns active services only (card 8).
	return fetchServices();
}

export function asFrontendOrderDetail(order: BackendOrderDetailDto): RepairOrderDto {
	return {
		id: order.id,
		orderNumber: order.orderNumber ?? order.id,
		clientName: order.client?.name ?? order.contactName ?? null,
		deviceName: [order.device.manufacturer, order.device.model].filter(Boolean).join(' '),
		serviceName: order.services.map((service) => service.name).join(', ') || null,
		price: Number(order.totalPrice),
		priceFrom: false,
		problem: order.problemDescription ?? null,
		status: order.status,
		createdAt: order.createdAt,
		preferredVisitAt: order.preferredVisitAt,
		statusTimeline: order.statusTimeline
	};
}

export async function fetchOrderById(id: string): Promise<RepairOrderDto> {
	if (isMockMode) {
		await delay();
		const order = orders.find((item) => item.id === id || item.orderNumber.toLowerCase() === id.toLowerCase());
		if (!order) throw new ApiError('Заявка не найдена', 404);
		return { ...order };
	}
	return asFrontendOrderDetail(await request<BackendOrderDetailDto>(`/orders/${encodeURIComponent(id)}`));
}

export async function createOrder(payload: CreateOrderPayload): Promise<CreateOrderResult> {
	if (isMockMode) {
		await delay(350);
		const orderNumber = `З-${String(nextOrderNumber++).padStart(6, '0')}`;
		const selectedServices = mockServices.filter((service) => payload.serviceIds.includes(service.id));
		const orderId = crypto.randomUUID();
		orders.unshift({
			id: orderId,
			orderNumber,
			clientName: payload.name,
			deviceName: `${payload.deviceManufacturer} ${payload.deviceModel}`.trim(),
			serviceName: selectedServices.map((service) => serviceMeta(service.name).displayName).join(', ') || 'Диагностика',
			price: selectedServices.reduce((sum, service) => sum + service.price, 0),
			priceFrom: false,
			problem: payload.problemDescription,
			status: 'PendingContact',
			createdAt: new Date().toISOString(),
			preferredVisitAt: payload.preferredVisitAt
		});
		return {
			id: orderId,
			orderNumber,
			requiresContactConfirmation: true,
			messengerLink: {
				channel: 'Vk',
				url: 'https://vk.me/pro_phone_demo',
				expiresAtUtc: new Date(Date.now() + 15 * 60_000).toISOString()
			},
			status: 'PendingContact'
		};
	}

	const result = await request<BackendCreateOrderResponse>('/orders', {
		method: 'POST',
		body: JSON.stringify({
			name: payload.name,
			phone: payload.phone,
			deviceType: payload.deviceType,
			deviceManufacturer: payload.deviceManufacturer,
			deviceModel: payload.deviceModel,
			preferredVisitAt: payload.preferredVisitAt,
			serviceIds: payload.serviceIds,
			problemDescription: payload.problemDescription
		})
	});
	return {
		id: result.id,
		orderNumber: result.orderNumber,
		requiresContactConfirmation: Boolean(result.requiresContactConfirmation),
		messengerLink: adaptMessengerLink(result.messengerLink),
		status: null
	};
}

/** Проверка сырой ссылки от API: канал VK, HTTPS-хост vk.me, валидный срок.
 *  Некорректная ссылка превращается в null — интерфейс уведёт в офлайн-сценарий,
 *  поддельный канал подставиться не может. */
function adaptMessengerLink(
	raw: { channel: string; url: string; expiresAtUtc: string } | null
): MessengerLinkDto | null {
	if (!raw || raw.channel !== 'Vk') return null;
	if (!/^https:\/\/vk\.me\//.test(raw.url)) return null;
	const expires = new Date(raw.expiresAtUtc);
	if (Number.isNaN(expires.getTime()) || expires.getTime() <= Date.now()) return null;
	return { channel: 'Vk', url: raw.url, expiresAtUtc: raw.expiresAtUtc };
}

export async function changeOrderStatus(orderId: string, next: RepairStatus): Promise<void> {
	if (isMockMode) {
		await delay(300);
		const order = orders.find((item) => item.id === orderId);
		if (!order) throw new ApiError('Заявка не найдена', 404);
		if (!order.status || !statusTransitions[order.status].includes(next)) {
			throw new ApiError(
				`Недопустимый переход статуса: ${order.status ? statusLabels[order.status] : 'не задан'} → ${statusLabels[next]}`,
				409
			);
		}
		order.status = next;
		order.statusTimeline = [
			...(order.statusTimeline ?? []),
			{
				status: next,
				statusName: statusLabels[next],
				changedAt: new Date().toISOString(),
				comment: null
			}
		];
		return;
	}
	await request<void>(`/orders/${encodeURIComponent(orderId)}/status`, {
		method: 'PATCH',
		body: JSON.stringify({ status: next })
	});
}

// ─── Client account (cards 4, 14, 18) ───────────────────────────────────────

export interface AccountOrderDto {
	id: string;
	/** Человеческий номер заявки (З-000001) из API. */
	orderNumber: string;
	clientName: string | null;
	clientPhone: string | null;
	device: string;
	repair: string;
	/** ISO date of the order creation. */
	createdAt: string;
	status: RepairStatus;
	price: number;
	expectedReady: string | null;
	timeline: { label: string; at: string }[];
}

function mapMeOrder(raw: BackendOrderListItemLike): AccountOrderDto {
	return {
		id: raw.id,
		clientName: null,
		clientPhone: null,
		device: [raw.device.manufacturer, raw.device.model].filter(Boolean).join(' '),
		repair: 'Диагностика',
		createdAt: raw.createdAt,
		orderNumber: raw.orderNumber ?? raw.id,
		status: (raw.status as AccountOrderDto['status']) ?? 'Ready',
		price: 0,
		expectedReady: null,
		timeline: (raw.statusTimeline ?? []).map((history) => ({
			label: history.statusName || statusLabels[history.status],
			at: new Date(history.changedAt).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'short' })
		}))
	};
}

interface BackendOrderListItemLike {
	id: string;
	orderNumber: string;
	status: string | null;
	device: { manufacturer: string; model: string };
	createdAt: string;
	statusTimeline?: RepairStatusHistoryDto[];
}

/** Orders of the signed-in client (mock mode: the demo account from the mockup). */
export async function fetchMyOrders(): Promise<AccountOrderDto[]> {
	if (isMockMode) {
		await delay();
		return accountMock.orders.map((order, index) => ({
			...order,
			orderNumber: `З-${String(1048 - index).padStart(6, '0')}`,
			timeline: [...order.timeline]
		}));
	}

	const items = await request<BackendOrderListItemLike[]>('/me/orders');
	// Без прогрева деталей каждой строки: карточка запрашивает деталь при
	// открытии — страница из 25 заявок не тратит квоту деталей (nginx 30/мин
	// на /orders/{id}) и не ловит 429 на чтении списков.
	return items.map(mapMeOrder);
}

/** Проверка перед success-экраном: заявка доступна клиенту и активирована
 *  (карточка 10: повторный код мог авторизовать прежний аккаунт). */
export async function isOrderActiveForClient(orderId: string): Promise<boolean> {
	try {
		const order = await fetchMyOrderById(orderId);
		return order.status !== null && order.status !== 'PendingContact';
	} catch {
		// 404/ошибка — заявка недоступна этому клиенту
		return false;
	}
}

export async function fetchMyOrderById(id: string): Promise<AccountOrderDto> {
	if (isMockMode) {
		await delay();
		const order = accountMock.orders.find((item) => item.id === id);
		if (!order) throw new ApiError('Заявка не найдена', 404);
		return { ...order, orderNumber: `З-${String(1048).padStart(6, '0')}`, timeline: [...order.timeline] };
	}
	const detail = await request<BackendOrderDetailDto>(`/me/orders/${encodeURIComponent(id)}`);
	const mapped = mapMeOrder({ id: detail.id, orderNumber: detail.orderNumber, status: detail.status, device: detail.device, createdAt: detail.createdAt, statusTimeline: detail.statusTimeline });
	mapped.repair = detail.services.map((service) => service.name).join(', ') || 'Замена / ремонт';
	mapped.price = Number(detail.totalPrice);
	mapped.clientName = detail.client?.name ?? detail.contactName ?? null;
	mapped.clientPhone = detail.client?.phone ?? null;
	mapped.timeline = detail.statusTimeline.map((history) => ({
		label: history.statusName || statusLabels[history.status],
		at: new Date(history.changedAt).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'short' })
	}));
	return mapped;
}
