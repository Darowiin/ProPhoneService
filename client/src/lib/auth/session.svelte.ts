import { browser } from '$app/environment';
import * as auth from '../../services/auth.ts';
import { isMockMode } from '../../services/api.ts';
import type { AuthSession, VkCodeTarget } from '../../services/auth.ts';

let current = $state<AuthSession | null>(null);
let recoveryCode = $state<string | null>(null);
let finishRecoveryPrompt: (() => void) | undefined;

function dismissRecoveryCode() {
	recoveryCode = null;
	finishRecoveryPrompt?.();
	finishRecoveryPrompt = undefined;
}

let restored = $state(false);

const STORAGE_KEY = 'pps-auth';

export function isTokenExpired(session: AuthSession | null): boolean {
	if (!session) return true;
	return Date.parse(session.accessTokenExpiresAtUtc) <= Date.now() + 30_000;
}

export function bearerToken(): string | null {
	return current && current.accessToken && !isTokenExpired(current) ? current.accessToken : null;
}

/**
 * Only the identity lives in localStorage — the bearer access token stays in
 * memory, so an XSS-gathered storage dump cannot be replayed against the API.
 * A reload gets a fresh access token from the HttpOnly refresh cookie.
 */
function persist(user: AuthSession | null): void {
	if (!browser) return;
	if (user) {
		const stored: StoredSession = {
			phone: user.phone,
			role: user.role,
			clientId: user.clientId,
			accessTokenExpiresAtUtc: user.accessTokenExpiresAtUtc
		};
		localStorage.setItem(STORAGE_KEY, JSON.stringify(stored));
	} else {
		localStorage.removeItem(STORAGE_KEY);
	}
}

interface StoredSession {
	phone: string;
	role: AuthSession['role'];
	clientId: string | null;
	/** Expiry timestamp only — the bearer token itself is not persisted. */
	accessTokenExpiresAtUtc: string;
}

async function restoreOnce(): Promise<void> {
	if (restored) return;
	const raw = browser ? localStorage.getItem(STORAGE_KEY) : null;
	let stored: StoredSession | null = null;
	if (raw) {
		try {
			stored = JSON.parse(raw) as StoredSession;
		} catch {
			localStorage.removeItem(STORAGE_KEY);
		}
	}
	try {
		// `ready` must flip only AFTER the refresh exchange settles: guards use
		// it to decide the redirect and would otherwise see an empty user for
		// the whole await and bounce the reloading user to /login.
		if (!stored) return;
		auth.rememberPhone(stored.phone);
		if (isMockMode) {
			// No refresh cookie exists without a backend: rebuild the session so
			// the mock flow can survive a reload. The token is a placeholder, so
			// re-creating it exposes nothing.
			current = {
				phone: stored.phone,
				role: stored.role,
				clientId: stored.clientId,
				accessToken: 'mock-access-token',
				accessTokenExpiresAtUtc: stored.accessTokenExpiresAtUtc
			};
		} else {
			const refreshed = await auth.refresh(stored.phone);
			if (refreshed) {
				current = refreshed;
				persist(refreshed);
				return;
			}
			// Without a usable identity the stored session cannot do anything.
			current = null;
			persist(null);
		}
	} finally {
		restored = true;
	}
}

export const session = {
	get recoveryCode() { return recoveryCode; },
	dismissRecoveryCode,
	/** Signed-in user, or null. Reactive. */
	get user(): AuthSession | null {
		return current;
	},
	/** True after the initial restore attempt (guards wait for it). */
	get ready(): boolean {
		return restored;
	},
	get role(): AuthSession['role'] | null {
		return current?.role ?? null;
	},
	start(phone: string, authSession: AuthSession): void {
		auth.rememberPhone(phone);
		current = authSession;
		persist(authSession);
	},
	requestCode(target: VkCodeTarget): Promise<void> {
		return auth.requestCode(target);
	},
	/** Exchanges the code for tokens and signs the user in. */
	async confirm(target: VkCodeTarget, code: string, phone = '', replaceRecoveryCode = false): Promise<AuthSession> {
		const { recoveryCode: issued, ...authSession } = await auth.confirm(target, code, phone, replaceRecoveryCode);
		auth.rememberPhone(phone);
		current = authSession;
		persist(authSession);

		if (issued) {
			const { promise, resolve } = Promise.withResolvers<void>();
			finishRecoveryPrompt = resolve;
			recoveryCode = issued;
			await promise;
		}

		return authSession;
	},
	async logout(): Promise<void> {
		// No dedicated logout endpoint in card 1: dropping the cookie happens
		// client-side (refresh will fail -> 401).
		dropSession();
	}
};

/** Call once from the root layout so a reload keeps the session. */
export function initSession(): void {
	if (!restored) void restoreOnce();
}

/** Clears the local session (e.g. on a failed refresh after 401). */
export function dropSession(): void {
	dismissRecoveryCode();
	current = null;
	persist(null);
}

/** API layer: a fresh access token from the /auth/refresh exchange replaces
 * the expired one in the reactive session (memory only, then re-persisted). */
export function installRefreshed(authSession: AuthSession): void {
	current = authSession;
	persist(authSession);
}
