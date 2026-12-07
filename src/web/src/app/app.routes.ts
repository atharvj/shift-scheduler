import { inject } from '@angular/core';
import { CanActivateFn, Router, Routes } from '@angular/router';
import { Session } from './api';

const signedIn: CanActivateFn = async () => {
  const session = inject(Session);
  const router = inject(Router);
  try {
    return await session.restore() ? true : router.createUrlTree(['/signin']);
  } catch {
    return router.createUrlTree(['/signin']);
  }
};

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'workspaces' },
  { path: 'signin', loadComponent: () => import('./account/account-pages').then(m => m.SignInPage) },
  { path: 'invite', loadComponent: () => import('./account/account-pages').then(m => m.InvitePage) },
  { path: 'workspaces', canActivate: [signedIn], loadComponent: () => import('./organizer/workspaces').then(m => m.Workspaces) },
  { path: 'organizations/:id/capacity', canActivate: [signedIn], loadComponent: () => import('./organizer/capacity').then(m => m.CapacityPlanning) },
  { path: 'organizations/:id', canActivate: [signedIn], loadComponent: () => import('./organizer/organizer').then(m => m.Organizer) },
  { path: 'my-schedule', canActivate: [signedIn], loadComponent: () => import('./account/member').then(m => m.MemberSchedule) },
  { path: '**', redirectTo: 'workspaces' },
];
