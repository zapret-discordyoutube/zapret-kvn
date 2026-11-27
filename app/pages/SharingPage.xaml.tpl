<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Кто подключается" Sub="Журнал обращений к раздаче обновлений в вашей сети"><Button Content="Очистить журнал" Command="{Binding ClearClientsCmd}" Padding="14,6"/></PageHeader>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="6"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
      <Grid Margin="14,10,14,4"><Grid.ColumnDefinitions><ColumnDefinition Width="110"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/><ColumnDefinition Width="100"/><ColumnDefinition Width="190"/></Grid.ColumnDefinitions>
        <TextBlock Text="Время" Style="{StaticResource Muted}"/><TextBlock Grid.Column="1" Text="Откуда" Style="{StaticResource Muted}"/><TextBlock Grid.Column="2" Text="Кто" Style="{StaticResource Muted}"/><TextBlock Grid.Column="3" Text="Размер" Style="{StaticResource Muted}"/><TextBlock Grid.Column="4" Text="Итог" Style="{StaticResource Muted}"/></Grid>
      <ListView Grid.Row="1" ItemsSource="{Binding Clients}" SelectionMode="None"><ListView.ItemTemplate><DataTemplate>
        <Grid Height="40"><Grid.ColumnDefinitions><ColumnDefinition Width="96"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/><ColumnDefinition Width="100"/><ColumnDefinition Width="190"/></Grid.ColumnDefinitions>
          <TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Address}" Style="{StaticResource Mono}" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Who}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding Size}" VerticalAlignment="Center"/><TextBlock Grid.Column="4" Text="{Binding Result}" VerticalAlignment="Center"/></Grid>
      </DataTemplate></ListView.ItemTemplate></ListView></Grid></Border>
  </Grid>
</UserControl>
