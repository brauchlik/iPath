<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { countryOptions, displayCountry, pickCountry } from '../account/countries';

// ACCT1: the country of the profile as a list with autocomplete (a text input with the browser's own suggestion list, so it works with keyboard and phone).
// The model is the stored text: nothing is written until a country is picked (the English name is stored) or the field is emptied. Text that names no country
// goes back to the last value on leaving the field, so a typing slip never stores a half word; an unknown stored value is shown as it is until then.
const props = defineProps<{ id: string; label: string }>();
const model = defineModel<string | null>({ required: true });
const { locale } = useI18n();
const options = computed(() => countryOptions(locale.value));
const text = ref(displayCountry(model.value, options.value));

watch([model, options], () => {
  text.value = displayCountry(model.value, options.value);
});

function commit() {
  if (!text.value.trim()) {
    if (model.value) model.value = '';
    text.value = '';
    return;
  }

  const picked = pickCountry(text.value, options.value);
  if (picked) {
    // Same country as the stored value (by any spelling the list knows): nothing changes, so an imported code or name is not rewritten by a look at the page.
    const current = pickCountry(model.value ?? '', options.value);
    if (current?.code !== picked.code) model.value = picked.english;
  }

  text.value = displayCountry(model.value, options.value);
}
</script>

<template>
  <div class="fld2 w-m">
    <label :for="props.id">{{ label }}</label>
    <input
      :id="props.id" v-model="text" :list="`${props.id}-list`" maxlength="100" autocomplete="off" data-testid="profile-country"
      @change="commit" @blur="commit"
    >
    <datalist :id="`${props.id}-list`"><option v-for="o in options" :key="o.code" :value="o.name" /></datalist>
  </div>
</template>
