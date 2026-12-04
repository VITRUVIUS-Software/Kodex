import { Routes } from '@angular/router';
import { Placeholder } from './placeholder';
import { Search } from './search/search';
import { SignIn } from './sign-in/sign-in';
import { adminGuard, personGuard, readerGuard } from './session';

// The pages of the later tasks are placeholders here; each task swaps in its own component.
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'search' },
  { path: 'sign-in', component: SignIn, title: 'Вход' },
  {
    path: '',
    canActivate: [readerGuard],
    children: [
      { path: 'search', component: Search, title: 'Поиск' },
      // Loaded on first use: the reading page brings its own PrimeNG overlays.
      { path: 'documents/:id', loadComponent: () => import('./document/document').then((m) => m.DocumentPage), title: 'Документ' },
      // One component for both: `/packs` opens the first pack; `/packs/:id` keeps the same instance.
      { path: 'packs', loadComponent: () => import('./packs/packs').then((m) => m.Packs), title: 'Паки' },
      { path: 'packs/:id', loadComponent: () => import('./packs/packs').then((m) => m.Packs), title: 'Пак' },
      { path: 'marks', loadComponent: () => import('./marks/marks').then((m) => m.Marks), title: 'Пометки', canActivate: [personGuard] },
      { path: 'favorites', loadComponent: () => import('./favorites/favorites').then((m) => m.Favorites), title: 'Избранное', canActivate: [personGuard] },
    ],
  },
  {
    path: 'admin',
    canActivate: [adminGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'state' },
      { path: 'state', component: Placeholder, title: 'Состояние' },
      { path: 'people', component: Placeholder, title: 'Люди и ключи' },
      { path: 'packs', component: Placeholder, title: 'Паки для всех' },
      { path: 'settings', component: Placeholder, title: 'Настройки' },
    ],
  },
  { path: '**', redirectTo: 'search' },
];
