import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { Code2 } from 'lucide-react';
import { PageHeader } from './PageHeader';

function renderHeader(ui: React.ReactElement) {
  return render(<MemoryRouter>{ui}</MemoryRouter>);
}

describe('PageHeader', () => {
  it('renders one level-1 heading with the title and the description', () => {
    renderHeader(<PageHeader icon={Code2} title="Queries" description="Saved SQL that subscriptions run." />);
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Queries');
    expect(screen.getByText('Saved SQL that subscriptions run.')).toBeInTheDocument();
  });

  it('shows the count once it is known and nothing while it is not', () => {
    const { rerender } = renderHeader(<PageHeader title="Queries" count={null} />);
    expect(screen.queryByText('1,480')).not.toBeInTheDocument();
    rerender(
      <MemoryRouter>
        <PageHeader title="Queries" count={1480} />
      </MemoryRouter>,
    );
    expect(screen.getByText(/1.480/)).toBeInTheDocument();
  });

  it('links a detail page back to its list and names a section without a link', () => {
    renderHeader(
      <PageHeader title="Revenue watch" parent={[{ label: 'Queries', to: '/queries' }, { label: 'Finance' }]} />,
    );
    const trail = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(screen.getByRole('link', { name: 'Queries' })).toHaveAttribute('href', '/queries');
    expect(trail).toHaveTextContent('Finance');
    expect(screen.queryByRole('link', { name: 'Finance' })).not.toBeInTheDocument();
  });
});
