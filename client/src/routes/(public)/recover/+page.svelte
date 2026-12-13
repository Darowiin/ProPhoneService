<script lang="ts">
	import Button from '#lib/components/Button.svelte';
	import { dropSession } from '#lib/auth/session.svelte.ts';
	import { ApiError, request } from '../../../services/api.ts';

	let step = $state<'request' | 'confirm' | 'done'>('request');
	let recoveryCode = $state('');
	let vkUserId = $state('');
	let code = $state('');
	let error = $state('');
	let busy = $state(false);

	async function submit(action: 'request' | 'confirm') {
		if (busy) return;
		busy = true;
		error = '';
		try {
			await request<void>('/auth/recovery/' + action, {
				method: 'POST', body: JSON.stringify({ recoveryCode: recoveryCode.trim(), vkUserId: vkUserId.trim(), code })
			});
			code = '';
			if (action === 'request') step = 'confirm';
			else {
				recoveryCode = '';
				vkUserId = '';
				dropSession();
				step = 'done';
			}
		} catch (cause) {
			error = cause instanceof ApiError ? cause.message : 'Не удалось связаться с сервером. Попробуйте ещё раз.';
		} finally {
			busy = false;
		}
	}
</script>

<section class="container section">
	<h1>Восстановление кабинета</h1>
	{#if step === 'done'}
		<p role="status">Новый VK привязан. Войдите через него, чтобы получить следующий резервный код.</p>
	{:else}
		<form onsubmit={(event) => { event.preventDefault(); if (step !== 'done') void submit(step); }}>
			{#if step === 'request'}
				<p>Разрешите сообщения сообщества в новом профиле VK, чтобы получить код.</p>
				<label>Резервный код<input type="password" maxlength="64" required autocomplete="off" bind:value={recoveryCode} /></label>
				<label>Новый профиль VK - ID, короткое имя или ссылка<input placeholder="https://vk.com/username" autocapitalize="none" spellcheck="false" maxlength="512" disabled={busy} required bind:value={vkUserId} /></label>
			{:else}
				<p>Введите шестизначный код из сообщения в новом профиле VK, чтобы перенести кабинет.</p>
				<label>Код подтверждения<input inputmode="numeric" pattern={'[0-9]{6}'} maxlength="6" required autocomplete="one-time-code" bind:value={code} /></label>
			{/if}
			{#if error}<p role="alert">{error}</p>{/if}
			<Button type="submit" disabled={busy}>{step === 'request' ? 'Получить код в VK' : 'Подтвердить замену VK'}</Button>
			{#if step === 'confirm'}
				<button type="button" disabled={busy} onclick={() => submit('request')}>Отправить код ещё раз</button>
				<button type="button" disabled={busy} onclick={() => { step = 'request'; code = ''; error = ''; }}>Изменить данные</button>
			{/if}
		</form>
	{/if}
	<a href="/login">Перейти ко входу</a>
</section>

<style>
	section { max-width: 34rem; }
	form, label { display: grid; gap: .75rem; }
	p, form { margin: 1rem 0; }
	input { padding: .8rem; border: 1px solid var(--border); border-radius: .6rem; background: var(--surface); }
	a, button { color: var(--accent); }
</style>
