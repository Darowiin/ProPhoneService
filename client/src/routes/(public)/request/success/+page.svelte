<script lang="ts">
	import { goto } from '$app/navigation';
	import { page } from '$app/state';
	import Button from '#lib/components/Button.svelte';
	import StatusBadge from '#lib/components/StatusBadge.svelte';
	import type { RepairOrderDto } from '../../../../services/api.ts';
	import { session } from '#lib/auth/session.svelte.ts';
	import { ApiError, fetchOrderById } from '../../../../services/api.ts';
	import { workshop } from '../../../../mocks/db.ts';

	let order = $state<RepairOrderDto | null>(null);
	let errorMessage = $state('');
	const orderId = $derived(page.url.searchParams.get('id') ?? '');

	$effect(() => {
		if (!orderId) {
			goto('/request');
			return;
		}
		if (!session.ready) return;

		let cancelled = false;
		order = null;
		errorMessage = '';

		fetchOrderById(orderId)
			.then((result) => {
				if (cancelled) return;
				if (result.status === 'Cancelled') {
					errorMessage = 'Заявка отменена';
				} else if (!result.status || result.status === 'PendingContact') {
					errorMessage = 'Заявка ещё не подтверждена';
				} else {
					order = result;
				}
			})
			.catch((error) => {
				if (cancelled) return;
				if (error instanceof ApiError && error.status === 404) {
					errorMessage = 'Заявка не найдена';
				} else if (error instanceof ApiError && error.status === 401) {
					errorMessage = 'Войдите в личный кабинет, чтобы проверить заявку';
				} else {
					errorMessage = 'Не удалось проверить статус заявки';
				}
			});

		return () => { cancelled = true; };
	});

	const date = $derived(order?.preferredVisitAt);
	const time = $derived(page.url.searchParams.get('time') ?? '');
	const dateFormatted = $derived(
		date
			? new Date(date.length === 10 ? `${date}T12:00:00Z` : date).toLocaleDateString('ru-RU', {
				day: 'numeric',
				month: 'long',
				timeZone: workshop.timeZone
			})
			: ''
	);

</script>

{#if orderId}
	<section class="container section success">
		<div class="card">
			{#if errorMessage}
				<h1 class="title" role="alert">{errorMessage}</h1>
				<div class="actions">
					<Button href={session.user ? '/account' : '/login'}>Личный кабинет</Button>
				</div>
			{:else if order}
				<div class="check" aria-hidden="true">
					<svg width="32" height="32" viewBox="0 0 24 24" fill="none">
						<path d="M5 12.5 10 17.5 19 7" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round" />
					</svg>
				</div>

				<h1 class="title">
					{order.orderNumber ? `Заявка №${order.orderNumber} принята` : 'Заявка принята'}
				</h1>

				<p class="text">
					Мы сохранили заявку. Мастер проведёт бесплатную диагностику и подтвердит стоимость.
					Начнём ремонт только после вашего согласия.
				</p>

				<dl class="recap">
					{#if order.orderNumber}
						<div><dt>Номер заявки</dt><dd>{order.orderNumber}</dd></div>
					{/if}
					{#if order.deviceName}
						<div><dt>Устройство</dt><dd>{order.deviceName}</dd></div>
					{/if}
					{#if order.serviceName}
						<div><dt>Услуги</dt><dd>{order.serviceName}</dd></div>
					{/if}
					{#if dateFormatted}
						<div><dt>Дата визита</dt><dd>{dateFormatted}{time ? `, ${time}` : ''}</dd></div>
					{/if}
					<div>
						<dt>Ориентировочная цена</dt>
						<dd>{order.price === null ? 'Уточнит мастер' : `от ${order.price} ₽`}</dd>
					</div>
				</dl>

				<div class="status-line">
					<span class="status-label">Статус заявки:</span>
					<StatusBadge status={order.status} />
				</div>

				<div class="actions">
					<Button href="/">На главную</Button>
				</div>
			{:else}
				<p class="text" role="status">Проверяем статус заявки…</p>
			{/if}
		</div>
	</section>
{/if}

<style>
	.success {
		display: flex;
		justify-content: center;
	}

	.card {
		max-width: 640px;
		width: 100%;
		background: var(--surface);
		border: 1px solid var(--border);
		border-radius: 24px;
		padding: 48px;
		text-align: center;
	}

	.check {
		width: 64px;
		height: 64px;
		border-radius: 50%;
		background: var(--accent);
		color: #ffffff;
		display: inline-flex;
		align-items: center;
		justify-content: center;
		margin-bottom: 24px;
	}

	.title {
		font-size: 22px;
		font-weight: 600;
		margin-bottom: 8px;
	}

	.text {
		color: var(--muted);
		font-size: 15px;
		line-height: 1.6;
	}

	.recap {
		display: flex;
		flex-wrap: wrap;
		gap: 12px 32px;
		justify-content: center;
		margin-top: 24px;
		padding: 20px;
		background: var(--bg);
		border-radius: 16px;
	}

	.recap div {
		display: flex;
		flex-direction: column;
		gap: 2px;
	}

	.recap dt {
		font-size: 11px;
		font-weight: 600;
		letter-spacing: 0.06em;
		text-transform: uppercase;
		color: var(--muted);
	}

	.recap dd {
		margin: 0;
		font-size: 14px;
		font-weight: 500;
	}

	.status-line {
		margin-top: 24px;
		display: flex;
		align-items: center;
		justify-content: center;
		gap: 10px;
		flex-wrap: wrap;
	}

	.status-label {
		font-size: 13px;
		color: var(--muted);
	}

	.actions {
		margin-top: 28px;
		display: flex;
		gap: 12px;
		justify-content: center;
		flex-wrap: wrap;
	}

	@media (max-width: 600px) {
		.card {
			padding: 28px 20px;
		}
	}
</style>
