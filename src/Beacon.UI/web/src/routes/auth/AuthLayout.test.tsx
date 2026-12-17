import { render, screen } from '@testing-library/react';
import { describe, it, expect } from 'vitest';
import { AuthLayout } from './AuthLayout';

describe('AuthLayout', () => {
  it('does not show the build identity before sign-in', () => {
    const { container } = render(
      <AuthLayout title="Welcome" subtitle="Sign in">
        <div>form</div>
      </AuthLayout>,
    );

    expect(screen.getByText('form')).toBeInTheDocument();
    expect(container.querySelector('[title^="Build "]')).toBeNull();
    expect(screen.queryByText('dev')).not.toBeInTheDocument();
  });

  it('puts the form before the brand panel and hides the panel from assistive technology', () => {
    const { container } = render(
      <AuthLayout title="Sign in to Beacon">
        <span>form</span>
      </AuthLayout>,
    );
    expect(screen.getByRole('heading', { level: 1, name: 'Sign in to Beacon' })).toBeInTheDocument();
    const main = container.querySelector('main')!;
    const panel = container.querySelector('aside')!;
    expect(main.compareDocumentPosition(panel) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(panel).toHaveAttribute('aria-hidden', 'true');
    // Nothing about the deployment before sign-in: no version pill, no clock, no status.
    expect(container.textContent).not.toMatch(/v\d+\.\d+|UTC|active/i);
  });
});
