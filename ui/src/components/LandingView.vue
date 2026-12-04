<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useFrontPage } from '../content/useFrontPage';
import MarkdownView from './MarkdownView.vue';
import NewsList from './NewsList.vue';
import PublicLayout from './PublicLayout.vue';
import SignInForm from './SignInForm.vue';

// The figures (members, cases, countries) come back when the backend counts them (U1.1 design review).
const { t } = useI18n();

// CT1: the headline and the text are the page named "front" when an admin has written it; until then the shipped texts show.
const { front, checked: frontChecked } = useFrontPage();
</script>

<template>
  <PublicLayout footer>
    <div class="landing">
      <div class="l-main">
        <h1 class="headline" tabindex="-1" data-testid="landing-headline">{{ front ? front.title : frontChecked ? t('account.landing.headline') : '' }}</h1>
        <MarkdownView v-if="front" class="intro" :source="front.body" :heading-offset="2" data-testid="landing-intro" />
        <p v-else-if="frontChecked" class="intro" data-testid="landing-intro">{{ t('account.landing.intro') }}</p>
        <p class="trust">{{ t('account.landing.trust') }}</p>
        <div class="signin-box"><SignInForm landing /></div>
        <p class="more-hint"><span aria-hidden="true">↓ </span>{{ t('account.landing.moreHint') }}</p>
      </div>
      <div class="l-side">
        <NewsList :limit="5" />
      </div>
    </div>
  </PublicLayout>
</template>
