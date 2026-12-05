import { Component, inject, output, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { problem, Session } from '../api';

@Component({
  selector: 'app-auth-form',
  imports: [ReactiveFormsModule],
  template: `
    <h1>{{ mode() === 'login' ? 'Sign in' : 'Create an account' }}</h1>
    <form class="form-stack" [formGroup]="form" (ngSubmit)="submit()">
      @if (error()) { <p class="alert error" role="alert">{{ error() }}</p> }
      <label>Username<input formControlName="username" autocomplete="username" required maxlength="32"></label>
      <label>Password
        <input formControlName="password" type="password"
          [autocomplete]="mode() === 'login' ? 'current-password' : 'new-password'" required maxlength="128"
          [attr.aria-describedby]="mode() === 'register' ? 'password-help' : null">
      </label>
      @if (mode() === 'register') { <small id="password-help" class="muted field-help">Use at least 12 characters.</small> }
      <button class="btn btn-primary" type="submit" [disabled]="busy()">
        {{ busy() ? 'Please wait…' : mode() === 'login' ? 'Sign in' : 'Create account' }}
      </button>
    </form>
    <p class="auth-switch">{{ mode() === 'login' ? 'New here?' : 'Already have an account?' }}
      <button class="text-link" type="button" (click)="toggle()">
        {{ mode() === 'login' ? 'Create an account' : 'Sign in' }}
      </button>
    </p>
  `,
})
export class AuthForm {
  private readonly session = inject(Session);
  readonly authenticated = output<void>();
  readonly mode = signal<'login' | 'register'>('login');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly form = inject(FormBuilder).nonNullable.group({
    username: ['', [Validators.required, Validators.pattern(/^[A-Za-z0-9_.-]{3,32}$/)]],
    password: ['', Validators.required],
  });

  toggle() {
    this.mode.update(mode => mode === 'login' ? 'register' : 'login');
    this.error.set('');
  }

  async submit() {
    const { username, password } = this.form.getRawValue();
    if (this.form.invalid || (this.mode() === 'register' && password.length < 12)) {
      this.error.set('Use a valid username and password. New passwords must have at least 12 characters.');
      return;
    }

    this.busy.set(true);
    this.error.set('');
    try {
      await this.session.authenticate(this.mode(), username, password);
      this.authenticated.emit();
    } catch (error) { this.error.set(problem(error)); }
    finally { this.busy.set(false); }
  }
}
