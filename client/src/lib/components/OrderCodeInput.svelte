<script lang="ts">
	let { onedit }: { onedit: (value: string) => void } = $props();
	let inputs: HTMLInputElement[] = $state([]);

	function fill(value: string) {
		onedit(value);
		inputs.forEach((input, index) => (input.value = value[index] ?? ''));
		inputs[Math.min(value.length, 5)]?.focus();
	}

	export function reset() {
		fill('');
	}

	function paste(event: ClipboardEvent) {
		event.preventDefault();
		const digits = event.clipboardData?.getData('text').replace(/\D/g, '').slice(0, 6);
		if (!digits) return;

		fill(digits);
	}

	function edit(index: number) {
		const input = inputs[index];
		input.value = input.value.replace(/\D/g, '').slice(-1);
		onedit(inputs.map((field) => field.value).join(''));
		if (input.value) inputs[index + 1]?.select();
	}

	function backspace(event: KeyboardEvent, index: number) {
		if (event.key === 'Backspace' && !inputs[index].value && index > 0) {
			event.preventDefault();
			inputs[index - 1].select();
		}
	}
</script>

<div class="code-group" role="group" aria-label="Код из 6 цифр">
	{#each [0, 1, 2, 3, 4, 5] as i (i)}
		<input
			class="code-input"
			type="text"
			inputmode="numeric"
			maxlength="1"
			autocomplete="one-time-code"
			aria-label={'Цифра ' + (i + 1)}
			bind:this={inputs[i]}
			oninput={() => edit(i)}
			onpaste={paste}
			onkeydown={(event) => backspace(event, i)}
		/>
	{/each}
</div>
