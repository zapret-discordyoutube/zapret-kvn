<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="О проекте" Sub="Открытое приложение для обхода блокировок"/>
    <Border Style="{StaticResource Card}" Padding="26">
      <Grid ColumnSpacing="24"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Image x:Name="AboutLogo" Width="104" Height="104" ToolTipService.ToolTip="Нажмите на щит"/>
        <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="Zapret KVN" FontSize="28" FontWeight="SemiBold"/><TextBlock Text="{Binding VersionLine}" Style="{StaticResource Muted}" FontSize="13"/><TextBlock Text="Каждый протокол работает на своём родном ядре, sing-box соединяет их с системой." Style="{StaticResource Muted}" FontSize="13" Margin="0,8,0,0" TextWrapping="Wrap"/></StackPanel>
      </Grid>
    </Border>
    <TextBlock Text="Ядра" Style="{StaticResource Section}"/>
    <ItemsControl ItemsSource="{Binding Cores}"><ItemsControl.ItemTemplate><DataTemplate>
      <Border Style="{StaticResource RowCard}" Padding="16,12">
        <Grid ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="44"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <Border Width="44" Height="44" CornerRadius="10" Background="#22808080" VerticalAlignment="Center"><FontIcon Glyph="{Binding Glyph}" FontSize="20" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Name}" FontSize="15" FontWeight="SemiBold"/><TextBlock Text="{Binding Role}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
          <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center"><TextBlock Text="{Binding Version}" Style="{StaticResource Mono}"/></Border>
          <StackPanel Grid.Column="3" Orientation="Horizontal" Spacing="6" VerticalAlignment="Center" MinWidth="110"><FontIcon Glyph="&#xE73E;" FontSize="14" Foreground="{Brush DiagBrush OkKey}"/><TextBlock Text="{Binding Status}" Style="{StaticResource Muted}"/></StackPanel>
        </Grid>
      </Border>
    </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
    <StackPanel Spacing="12" Margin="0,24,0,0">
    <Row Icon="E897" Title="Экскурсия по приложению" Desc="Короткий показ: где что находится и с чего начать"><Button Content="Показать экскурсию" Command="{Binding StartTourCmd}" Padding="14,6"/></Row>
    <Row Icon="E946" Title="Dev-сборка" Desc="Первая сборка нового приложения: без автообновления, несколько протоколов и страниц ещё впереди"/>
    </StackPanel>
  </StackPanel></ScrollViewer>
</UserControl>
